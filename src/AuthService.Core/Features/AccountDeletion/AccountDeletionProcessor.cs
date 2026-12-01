using AuthService.Core.Abstractions;
using AuthService.Core.Features.Events;
using AuthService.Domain.AccountDeletion;
using AuthService.Domain.AuditLog;
using AuthService.Domain.Invitations;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace AuthService.Core.Features.AccountDeletion;

/// <summary>
/// Удаление аккаунтов, чей срок вышел (15.3). На каждый запрос: прочитать человека → ещё раз проверить «последний админ» (за срок роли могли измениться:
/// тогда не удаляем, запрос — «остановлен», в журнал и метрику) → убрать данные сервиса (устройства входа, приглашения на его адреса, имя в журнале) →
/// удалить пользователя в Keycloak (с ним уходят атрибуты, в том числе согласие) → поставить <c>user.deleted</c> в очередь подписчикам → отметить запрос
/// выполненным → записать в журнал «аккаунт удалён» (только id).
/// <para>
/// Повторы безопасны: сбой Keycloak или базы возвращает запрос в очередь (следующий круг), «пользователя уже нет» — не ошибка (прошлый круг упал после
/// удаления: данные уже убраны, остаётся событие). Несколько экземпляров сервиса не берут один запрос (<see cref="IAccountDeletionStore.ClaimDueAsync"/>),
/// а событие не задваивается: отпечаток <see cref="UserEvents.DeletedFingerprint"/> общий с опросом журнала Keycloak, который тоже увидит удаление.
/// Данные сервиса убираются до удаления в Keycloak, потому что после него телефон и почту взять уже негде.
/// </para>
/// </summary>
public sealed partial class AccountDeletionProcessor(
    IAccountDeletionStore store,
    IIdentityAdmin identityAdmin,
    LastAdminCheck lastAdmin,
    IInvitationStore invitations,
    ILoginDeviceStore devices,
    IAuditLog auditLog,
    IExternalEventStore externalEvents,
    UserEvents userEvents,
    AccountDeletionAudit audit,
    IOptions<AccountDeletionOptions> options,
    TimeProvider timeProvider,
    ILogger<AccountDeletionProcessor> logger)
{
    private readonly AccountDeletionOptions _options = options.Value;

    /// <summary>Один круг: взять запросы, срок которых вышел, и обработать; возвращает, сколько взято.</summary>
    public async Task<int> ProcessDueAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        IReadOnlyList<AccountDeletionRequest> due = await store.ClaimDueAsync(
            Math.Max(1, _options.BatchSize), TimeSpan.FromSeconds(Math.Max(1, _options.LeaseSeconds)), now, cancellationToken);
        foreach (AccountDeletionRequest request in due)
        {
            try
            {
                await ProcessAsync(request, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Один запрос не должен остановить остальные: вернуть в очередь, следующий круг повторит.
                AuthMetrics.AccountDeletionResult("error");
                LogFailed(logger, request.UserId, exception);
                await ReleaseQuietlyAsync(request.Id);
            }
        }

        return due.Count;
    }

    private async Task ProcessAsync(AccountDeletionRequest request, CancellationToken cancellationToken)
    {
        Guid userId = request.UserId;
        Result<IdentityUser, Error> user = await identityAdmin.GetUserAsync(userId, cancellationToken);
        if (user.IsFailure && user.Error.Type != ErrorType.NOT_FOUND)
        {
            await FailAsync(request, "Keycloak did not return the user", cancellationToken);
            return;
        }

        if (user.IsSuccess)
        {
            // Повторное правило: за время ожидания людей и роли могли поменяться.
            Result<IReadOnlyList<string>, Error> apps = await lastAdmin.LastAdminOfAsync(userId, cancellationToken);
            if (apps.IsFailure)
            {
                await FailAsync(request, "Keycloak did not return roles", cancellationToken);
                return;
            }

            if (apps.Value.Count > 0)
            {
                await BlockAsync(request, apps.Value, cancellationToken);
                return;
            }

            await EraseServiceDataAsync(user.Value, cancellationToken);
            UnitResult<Error> deleted = await identityAdmin.DeleteUserAsync(userId, cancellationToken);
            if (deleted.IsFailure && deleted.Error.Type != ErrorType.NOT_FOUND)
            {
                await FailAsync(request, "Keycloak did not delete the user", cancellationToken);
                return;
            }
        }
        else
        {
            // Пользователя уже нет (прошлый круг упал после удаления или его удалили в консоли): данные по id всё равно убираем.
            await EraseServiceDataAsync(null, userId, cancellationToken);
        }

        DateTimeOffset now = timeProvider.GetUtcNow();

        // Событие подписчикам: отпечаток общий с опросом журнала Keycloak — второго события не будет, кто бы ни пришёл первым. Сбой чтения подписок — исключение:
        // пользователь уже удалён, повтор на следующем круге поставит событие, а не потеряет его.
        IReadOnlyList<OutboxEvent> events = await userEvents.BuildAsync(
            EventTypes.USER_DELETED,
            userId,
            app: null,
            new { source = "self_service", reason = "requested_by_user", requestedAt = request.RequestedAt },
            now,
            cancellationToken);
        await externalEvents.RecordAsync(UserEvents.DeletedFingerprint(userId), now, events, cancellationToken);

        if (await store.TryCompleteAsync(request.Id, now, cancellationToken))
        {
            AuthMetrics.AccountDeletionResult("completed");
            await audit.RecordAsync(
                AuditActions.ACCOUNT_DELETED, userId, new { source = "self_service", requestedAt = request.RequestedAt }, byPerson: false, cancellationToken);
        }
    }

    private Task EraseServiceDataAsync(IdentityUser user, CancellationToken cancellationToken) =>
        EraseServiceDataAsync(user, user.Id, cancellationToken);

    private async Task EraseServiceDataAsync(IdentityUser? user, Guid userId, CancellationToken cancellationToken)
    {
        List<string> addresses = [];
        if (user is not null)
        {
            AddAddress(addresses, InvitationChannel.Phone, user.Phone);
            AddAddress(addresses, InvitationChannel.Phone, user.Username);
            AddAddress(addresses, InvitationChannel.Email, user.Email);
            AddAddress(addresses, InvitationChannel.Email, user.Username);
        }

        IReadOnlyList<Guid> invitationIds = await invitations.EraseForPersonAsync(userId, addresses, cancellationToken);
        await devices.DeleteForUserAsync(userId, cancellationToken);
        await auditLog.EraseUserAsync(userId, invitationIds, cancellationToken);
    }

    // Приглашения хранят адрес приведённым (номер цифрами, почта строчными); логин — номер цифрами или почта.
    private static void AddAddress(List<string> addresses, InvitationChannel channel, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || (channel == InvitationChannel.Email) != value.Contains('@', StringComparison.Ordinal))
        {
            return;
        }

        string address = Invitation.NormalizeAddress(channel, value);
        if (address.Length > 0 && !addresses.Contains(address, StringComparer.Ordinal))
        {
            addresses.Add(address);
        }
    }

    private async Task BlockAsync(AccountDeletionRequest request, IReadOnlyList<string> apps, CancellationToken cancellationToken)
    {
        if (await store.TryBlockAsync(request.Id, apps, timeProvider.GetUtcNow(), cancellationToken))
        {
            AuthMetrics.AccountDeletionResult("blocked");
            await audit.RecordAsync(
                AuditActions.ACCOUNT_DELETION_BLOCKED, request.UserId, new { reason = "last_admin", apps }, byPerson: false, cancellationToken);
        }
    }

    private async Task FailAsync(AccountDeletionRequest request, string reason, CancellationToken cancellationToken)
    {
        AuthMetrics.AccountDeletionResult("error");
        LogRetry(logger, request.UserId, reason);
        await store.ReleaseAsync(request.Id, cancellationToken);
    }

    private async Task ReleaseQuietlyAsync(Guid id)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await store.ReleaseAsync(id, timeout.Token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Не вернули — запрос освободится по истечении аренды.
            LogReleaseFailed(logger, id, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Account deletion of user {UserId} failed; will retry")]
    private static partial void LogFailed(ILogger logger, Guid userId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account deletion of user {UserId} postponed: {Reason}")]
    private static partial void LogRetry(ILogger logger, Guid userId, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account deletion request {RequestId} was not released; the lease will expire")]
    private static partial void LogReleaseFailed(ILogger logger, Guid requestId, Exception exception);
}
