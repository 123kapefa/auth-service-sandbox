using AuthService.Core.Abstractions;
using AuthService.Core.Features.Admin;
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
/// Удаление аккаунтов, чей срок вышел (15.3). На каждый запрос: продлить аренду (запрос отменён или перехвачен — выйти) → прочитать человека → под общей
/// блокировкой «удаление админов» ещё раз проверить «последний админ» (за срок роли могли измениться: тогда не удаляем, запрос — «остановлен», в журнал и
/// метрику) → точка невозврата (аренда и отметка «начато» одним UPDATE: отмена, пришедшая во время проверки, выигрывает и пользователь не удаляется) →
/// удалить пользователя в Keycloak (с ним уходят атрибуты, в том числе согласие) → отозвать его токены → убрать данные сервиса (устройства входа,
/// приглашения на его адреса, имя в журнале, старые и новые номер и почта в очереди событий) → поставить <c>user.deleted</c> в очередь подписчикам →
/// отметить запрос выполненным → записать в журнал «аккаунт удалён» (только id).
/// <para>
/// Порядок «сначала Keycloak, потом данные сервиса»: сбой Keycloak не должен оставить человека с живым аккаунтом, но уже стёртыми приглашениями, устройствами и
/// именами в журнале (запрос потом можно отменить). Адреса для приглашений берутся из уже прочитанного пользователя. Если стирание упало после удаления в
/// Keycloak, следующий круг идёт по ветке «пользователя уже нет»: данные стираются по id, а адреса недоступны — допустимая потеря: приглашения на адрес без
/// привязки к id остаются в таблице до срока хранения (15.4); устройства, имена в журнале и события очереди стираются по id полностью.
/// </para>
/// <para>
/// Повторы безопасны: сбой Keycloak или базы возвращает запрос в очередь с растущей паузой (1 минута, 2, 4… до часа — стабильно падающие запросы не вытесняют
/// остальные), «пользователя уже нет» — не ошибка (прошлый круг упал после удаления: остаётся стереть данные и поставить событие). Несколько экземпляров
/// сервиса не берут один запрос (<see cref="IAccountDeletionStore.ClaimDueAsync"/>), а событие не задваивается: отпечаток
/// <see cref="UserEvents.DeletedFingerprint"/> общий с опросом журнала Keycloak, который тоже увидит удаление.
/// </para>
/// <para>
/// Отзыв токенов (<see cref="AccessRevoker.RevokeDeletedUserAsync"/>) идемпотентен — это запись отметок со сроком жизни токена, но его сбой круг не повторяет:
/// токены живут не дольше 15 минут, а задержка запроса из-за недоступного Redis отложила бы событие подписчикам и стирание данных.
/// Сбой логируется и считается в метрике; ветка «пользователя уже нет» отзывает доступ ещё раз.
/// </para>
/// </summary>
public sealed partial class AccountDeletionProcessor(
    IAccountDeletionStore store,
    IIdentityAdmin identityAdmin,
    LastAdminCheck lastAdmin,
    AccessRevoker accessRevoker,
    IInvitationStore invitations,
    ILoginDeviceStore devices,
    IAuditLog auditLog,
    IOutboxStore outbox,
    IExternalEventStore externalEvents,
    UserEvents userEvents,
    AccountDeletionAudit audit,
    IOptions<AccountDeletionOptions> options,
    TimeProvider timeProvider,
    ILogger<AccountDeletionProcessor> logger)
{
    private static readonly TimeSpan s_firstRetry = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan s_maxRetry = TimeSpan.FromHours(1);

    private readonly AccountDeletionOptions _options = options.Value;

    /// <summary>Пауза после сбоя: 1 минута, 2, 4, 8… не больше часа; <paramref name="attempts"/> — сколько раз запрос уже брали.</summary>
    public static TimeSpan RetryDelay(int attempts)
    {
        int doublings = Math.Clamp(attempts - 1, 0, 12);
        TimeSpan delay = TimeSpan.FromTicks(s_firstRetry.Ticks << doublings);
        return delay > s_maxRetry ? s_maxRetry : delay;
    }

    /// <summary>Один круг: взять запросы, срок которых вышел, и обработать; возвращает, сколько взято.</summary>
    public async Task<int> ProcessDueAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        IReadOnlyList<AccountDeletionRequest> due = await store.ClaimDueAsync(
            Math.Max(1, _options.BatchSize), Lease, now, cancellationToken);
        foreach (AccountDeletionRequest request in due)
        {
            // Номер взятия запоминаем сразу: в хранилище в памяти запрос — тот же объект, и номер у него может смениться, если его возьмёт другой круг.
            int attempt = request.Attempts;
            try
            {
                await ProcessAsync(request, attempt, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Один запрос не должен остановить остальные: вернуть в очередь с паузой, следующий круг повторит.
                AuthMetrics.AccountDeletionResult("error");
                LogFailed(logger, request.UserId, exception);
                await ReleaseQuietlyAsync(request.Id, attempt);
            }
        }

        return due.Count;
    }

    private TimeSpan Lease => TimeSpan.FromSeconds(Math.Max(1, _options.LeaseSeconds));

    private DateTimeOffset LeaseUntil() => timeProvider.GetUtcNow() + Lease;

    private async Task ProcessAsync(AccountDeletionRequest request, int attempt, CancellationToken cancellationToken)
    {
        Guid userId = request.UserId;

        // Запрос ждал в пачке за другими: за это время его могли отменить или перехватить (аренда истекла). Не удаляем — выходим без ошибки.
        if (!await store.TryExtendLeaseAsync(request.Id, attempt, LeaseUntil(), cancellationToken))
        {
            return;
        }

        Result<IdentityUser, Error> user = await identityAdmin.GetUserAsync(userId, cancellationToken);
        if (user.IsFailure && user.Error.Type != ErrorType.NOT_FOUND)
        {
            await FailAsync(request, attempt, "Keycloak did not return the user", cancellationToken);
            return;
        }

        if (user.IsSuccess)
        {
            if (!await DeleteUserAsync(request, attempt, user.Value, cancellationToken))
            {
                return;
            }
        }
        else
        {
            // Пользователя уже нет (прошлый круг упал после удаления или его удалили в консоли): отмена здесь тоже закрывается, данные по id всё равно убираем.
            if (!await store.TryBeginDeletionAsync(request.Id, attempt, LeaseUntil(), timeProvider.GetUtcNow(), cancellationToken))
            {
                return;
            }

            await RevokeQuietlyAsync(userId, [], cancellationToken);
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

    /// <summary>
    /// Пользователь есть в Keycloak: под общей блокировкой проверить «последний админ», перейти точку невозврата и удалить; затем отозвать токены и стереть данные
    /// сервиса. false — запрос дальше не идёт (блокировку держит другой, остановлен, отменён, сбой Keycloak): всё уже отмечено в хранилище.
    /// </summary>
    private async Task<bool> DeleteUserAsync(AccountDeletionRequest request, int attempt, IdentityUser user, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> sessionIds;
        await using (IAsyncDisposable? adminLock = await store.TryLockAdminDeletionAsync(cancellationToken))
        {
            if (adminLock is null)
            {
                // Другая реплика проверяет и удаляет админа: ждём следующего круга без паузы и без траты попытки.
                LogAdminLockBusy(logger, request.UserId);
                await store.ReleaseAsync(request.Id, attempt, retryAt: null, cancellationToken);
                return false;
            }

            // Владельцу защиту могли поставить после запроса (scripts/project/owner.py): такой аккаунт не удаляется, пока защита стоит.
            if (user.OwnerProtected)
            {
                await BlockAsync(request, [], "owner_protected", cancellationToken);
                return false;
            }

            // Повторное правило: за время ожидания людей и роли могли поменяться. Две реплики с двумя последними админами не обгоняют друг друга: проверка и
            // удаление идут под одной блокировкой, второй увидит, что первого уже нет.
            Result<IReadOnlyList<string>, Error> apps = await lastAdmin.LastAdminOfAsync(user.Id, cancellationToken);
            if (apps.IsFailure)
            {
                await FailAsync(request, attempt, "Keycloak did not return roles", cancellationToken);
                return false;
            }

            if (apps.Value.Count > 0)
            {
                await BlockAsync(request, apps.Value, "last_admin", cancellationToken);
                return false;
            }

            sessionIds = await accessRevoker.SessionIdsAsync(user.Id, cancellationToken);

            // Проверка могла быть долгой: отмена пришла, аренда истекла и запрос взяла другая реплика — тогда не удаляем. Аренда и «начато» — одним UPDATE.
            if (!await store.TryBeginDeletionAsync(request.Id, attempt, LeaseUntil(), timeProvider.GetUtcNow(), cancellationToken))
            {
                return false;
            }

            UnitResult<Error> deleted = await identityAdmin.DeleteUserAsync(user.Id, cancellationToken);
            if (deleted.IsFailure && deleted.Error.Type != ErrorType.NOT_FOUND)
            {
                await FailAsync(request, attempt, "Keycloak did not delete the user", cancellationToken);
                return false;
            }
        }

        await RevokeQuietlyAsync(user.Id, sessionIds, cancellationToken);
        await EraseServiceDataAsync(user, user.Id, cancellationToken);
        return true;
    }

    private async Task RevokeQuietlyAsync(Guid userId, IReadOnlyList<string> sessionIds, CancellationToken cancellationToken)
    {
        try
        {
            await accessRevoker.RevokeDeletedUserAsync(userId, sessionIds, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AuthMetrics.AccountDeletionResult("revoke_error");
            LogRevokeFailed(logger, userId, exception);
        }
    }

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
        await outbox.AnonymizeUserEventsAsync(userId, cancellationToken);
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

    private async Task BlockAsync(AccountDeletionRequest request, IReadOnlyList<string> apps, string reason, CancellationToken cancellationToken)
    {
        if (await store.TryBlockAsync(request.Id, apps, timeProvider.GetUtcNow(), cancellationToken))
        {
            AuthMetrics.AccountDeletionResult("blocked");
            await audit.RecordAsync(
                AuditActions.ACCOUNT_DELETION_BLOCKED, request.UserId, new { reason, apps }, byPerson: false, cancellationToken);
        }
    }

    private async Task FailAsync(AccountDeletionRequest request, int attempt, string reason, CancellationToken cancellationToken)
    {
        AuthMetrics.AccountDeletionResult("error");
        LogRetry(logger, request.UserId, reason);
        await store.ReleaseAsync(request.Id, attempt, timeProvider.GetUtcNow() + RetryDelay(attempt), cancellationToken);
    }

    private async Task ReleaseQuietlyAsync(Guid id, int attempt)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await store.ReleaseAsync(id, attempt, timeProvider.GetUtcNow() + RetryDelay(attempt), timeout.Token);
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Account deletion of user {UserId} postponed: another replica is deleting an admin")]
    private static partial void LogAdminLockBusy(ILogger logger, Guid userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tokens of deleted user {UserId} were not revoked; they expire on their own")]
    private static partial void LogRevokeFailed(ILogger logger, Guid userId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account deletion request {RequestId} was not released; the lease will expire")]
    private static partial void LogReleaseFailed(ILogger logger, Guid requestId, Exception exception);
}
