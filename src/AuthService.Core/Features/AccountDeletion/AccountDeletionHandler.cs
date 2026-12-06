using AuthService.Contracts.Me;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Admin;
using AuthService.Domain.AccountDeletion;
using AuthService.Domain.AuditLog;
using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.Options;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.AccountDeletion;

/// <summary>Кто просит удалить аккаунт: id и когда вошёл (auth_time).</summary>
public sealed record AccountDeletionActor(Guid Id, DateTimeOffset? AuthenticatedAt);

/// <summary>
/// Удаление аккаунта самим человеком (15.3): запрос, состояние, отмена. Запрос — только после недавнего входа (5 минут, как смена способов входа) и с явным
/// подтверждением; единственному админу приложения — отказ (<c>account_deletion.last_admin</c>). После запроса аккаунт работает как обычно
/// <see cref="AccountDeletionOptions.GraceDays"/> дней, человек может отменить. Само удаление — <see cref="AccountDeletionProcessor"/>.
/// Повторный запрос при ожидающем ничего не меняет (срок не сдвигается), отмена без запроса — тоже: оба возвращают текущее состояние.
/// </summary>
public sealed class AccountDeletionHandler(
    IAccountDeletionStore store,
    IIdentityAdmin identityAdmin,
    IValidator<RequestAccountDeletionRequest> validator,
    LastAdminCheck lastAdmin,
    AccountDeletionAudit audit,
    IOptions<AccountDeletionOptions> options,
    TimeProvider timeProvider)
{
    private readonly AccountDeletionOptions _options = options.Value;

    public async Task<Result<AccountDeletionResponse, Error>> GetAsync(Guid userId, CancellationToken cancellationToken)
    {
        AccountDeletionRequest? latest = await store.FindLatestAsync(userId, cancellationToken);
        return ToResponse(latest);
    }

    public async Task<Result<AccountDeletionResponse, Error>> RequestAsync(
        AccountDeletionActor actor, RequestAccountDeletionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);

        ValidationResult validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return validation.ToError();
        }

        // Украденная сессия не удалит аккаунт: нужен недавний вход.
        DateTimeOffset now = timeProvider.GetUtcNow();
        if (actor.AuthenticatedAt is not { } loggedIn || now - loggedIn > Admin.UseCases.AppUserRoles.UserRolesHandler.RecentLogin)
        {
            return AdminErrors.ReauthenticationRequired();
        }

        if (await store.FindPendingAsync(actor.Id, cancellationToken) is { } pending)
        {
            return ToResponse(pending);
        }

        // Защищённый владелец проекта не удаляет себя запросом: защита снимается только на сервере (ADR 0035).
        Result<IdentityUser, Error> self = await identityAdmin.GetUserAsync(actor.Id, cancellationToken);
        if (self.IsFailure)
        {
            return self.Error;
        }

        if (self.Value.OwnerProtected)
        {
            return AccountDeletionErrors.OwnerProtected();
        }

        Result<IReadOnlyList<string>, Error> apps = await lastAdmin.LastAdminOfAsync(actor.Id, cancellationToken);
        if (apps.IsFailure)
        {
            return apps.Error;
        }

        if (apps.Value.Count > 0)
        {
            return AccountDeletionErrors.LastAdmin(apps.Value);
        }

        AccountDeletionRequest created = AccountDeletionRequest.Create(actor.Id, now, _options.Grace);
        if (!await store.AddAsync(created, cancellationToken))
        {
            // Два запроса одновременно: второй видит запись первого.
            return ToResponse(await store.FindPendingAsync(actor.Id, cancellationToken));
        }

        AuthMetrics.AccountDeletionResult("requested");
        await audit.RecordAsync(
            AuditActions.ACCOUNT_DELETION_REQUESTED, actor.Id, new { scheduledAt = created.ScheduledAt, graceDays = _options.Grace.Days }, byPerson: true, cancellationToken);
        return ToResponse(created);
    }

    public async Task<Result<AccountDeletionResponse, Error>> CancelAsync(Guid userId, CancellationToken cancellationToken)
    {
        AccountDeletionCancelResult result = await store.TryCancelAsync(userId, timeProvider.GetUtcNow(), cancellationToken);
        if (result == AccountDeletionCancelResult.InProgress)
        {
            return AccountDeletionErrors.InProgress();
        }

        if (result == AccountDeletionCancelResult.Cancelled)
        {
            AuthMetrics.AccountDeletionResult("cancelled");
            await audit.RecordAsync(AuditActions.ACCOUNT_DELETION_CANCELLED, userId, new { }, byPerson: true, cancellationToken);
        }

        return await GetAsync(userId, cancellationToken);
    }

    private AccountDeletionResponse ToResponse(AccountDeletionRequest? request) =>
        request?.Status switch
        {
            AccountDeletionStatus.Pending => new AccountDeletionResponse("pending", request.RequestedAt, request.ScheduledAt, _options.Grace.Days, []),
            AccountDeletionStatus.Blocked => new AccountDeletionResponse("blocked", request.RequestedAt, request.ScheduledAt, _options.Grace.Days, request.BlockedApps),
            _ => new AccountDeletionResponse("none", null, null, _options.Grace.Days, []),
        };
}
