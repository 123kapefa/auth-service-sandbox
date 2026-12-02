using System.Globalization;
using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Admin.UseCases.AppUserRoles;
using AuthService.Core.Features.Admin.UseCases.GetUser;
using AuthService.Core.Features.Events;
using AuthService.Domain.AuditLog;
using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.Logging;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.UserPhone;

/// <summary>
/// Смена номера за человека (16.2): поддержка делает то, что человек делает сам на странице Keycloak (действие platform-update-phone), по тем же правилам:
/// номер настоящий (E.164, PhoneNumbers), другой, не занят другим аккаунтом, не чаще раза в сутки. Вместо кода на новый номер — подтверждение админа
/// (повторный ввод в окне) и недавний вход: смена номера — это смена логина и адреса кодов, украденная сессия админа не должна уводить чужие аккаунты.
/// Сам себе номер менять нельзя — для этого кабинет.
/// <para>
/// Что происходит: логин-номер и атрибут phone меняются (phone_changed_at и phone_previous — как у плагина), письмо на подтверждённую почту человека (нет её —
/// без письма, это видно в записи журнала), запись в журнал (прежний и новый номер — это журнал админа; в логи и метки они не попадают), событие
/// user.phone_changed подписчикам с source=support, все сессии человека завершаются (старые токены отзываются сразу). Номер, логин и сессии
/// меняются раньше записи в журнал: сбой завершения сессий — ошибка, но смена и запись уже есть, повторить можно «Выйти везде».
/// </para>
/// </summary>
public sealed partial class ChangePhoneHandler(
    IIdentityAdmin identityAdmin,
    IValidator<ChangePhoneRequest> validator,
    AdminTargets targets,
    AccessRevoker revoker,
    IAccountNotices notices,
    AdminAudit audit,
    UserEvents userEvents,
    GetUserHandler getUser,
    TimeProvider timeProvider,
    ILogger<ChangePhoneHandler> logger)
{
    /// <summary>Как у плагина (PhoneChangeRules.INTERVAL): номер меняют не чаще раза в сутки.</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromDays(1);

    /// <summary>Название действия в метрике support_actions.</summary>
    public const string METRIC_ACTION = "phone_change";

    public async Task<Result<UserDetailResponse, Error>> HandleAsync(
        RoleChangeActor actor,
        Guid userId,
        ChangePhoneRequest request,
        CancellationToken cancellationToken)
    {
        Result<UserDetailResponse, Error> result = await ChangeAsync(actor, userId, request, cancellationToken);
        AuthMetrics.SupportAction(METRIC_ACTION, result.IsSuccess ? "ok" : result.Error.Type == ErrorType.FAILURE ? "error" : "refused");
        return result;
    }

    private async Task<Result<UserDetailResponse, Error>> ChangeAsync(
        RoleChangeActor actor,
        Guid userId,
        ChangePhoneRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);

        ValidationResult validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return validation.ToError();
        }

        if (actor.Id == userId)
        {
            return AdminErrors.SelfSignIn();
        }

        Result<IdentityUser, Error> found = await targets.FindAsync(userId, onlyCustomers: false, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error;
        }

        if (actor.AuthenticatedAt is not { } loggedIn || timeProvider.GetUtcNow() - loggedIn > UserRolesHandler.RecentLogin)
        {
            return AdminErrors.ReauthenticationRequired();
        }

        IdentityUser user = found.Value;
        _ = PhoneNumbers.TryToLogin(request.Phone, out string login); // проверено валидатором
        string? previous = PhoneNumbers.CurrentLogin(user.Phone, user.Username);

        // Порядок проверок — как у плагина (PhoneChangeRules.check): частота, тот же номер, занят.
        DateTimeOffset now = timeProvider.GetUtcNow();
        if (user.PhoneChangedAt is { } changedAt && changedAt + MinInterval > now)
        {
            return AdminErrors.PhoneTooOften(changedAt + MinInterval);
        }

        if (string.Equals(login, previous, StringComparison.Ordinal))
        {
            return AdminErrors.PhoneSame();
        }

        Result<IReadOnlyList<IdentityUser>, Error> owners = await identityAdmin.FindUsersByPhoneAsync(login, cancellationToken);
        if (owners.IsFailure)
        {
            return owners.Error;
        }

        if (owners.Value.Any(owner => owner.Id != userId))
        {
            return AdminErrors.PhoneTaken();
        }

        // Логин-номер меняется вместе с номером: код на старый номер больше не найдёт этот аккаунт. У входа по почте логин — адрес, он остаётся.
        string? username = PhoneNumbers.IsPhoneLogin(user.Username) ? login : null;
        UnitResult<Error> changed = await identityAdmin.UpdateUserAsync(
            userId,
            new UserChanges(
                null,
                new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["phone"] = PhoneNumbers.ToE164(login),
                    [UserAttributes.PHONE_CHANGED_AT] = now.ToString("O", CultureInfo.InvariantCulture),
                    [UserAttributes.PHONE_PREVIOUS] = previous is null ? null : PhoneNumbers.ToE164(previous),
                },
                username),
            cancellationToken);
        if (changed.IsFailure)
        {
            return changed.Error;
        }

        string notice = await NotifyAsync(user, login, cancellationToken);
        string? previousE164 = previous is null ? null : PhoneNumbers.ToE164(previous);
        string newE164 = PhoneNumbers.ToE164(login);
        IReadOnlyList<OutboxEvent> events = await userEvents.TryBuildAsync(
            EventTypes.USER_PHONE_CHANGED,
            userId,
            null,
            new { phone = new { old = previousE164, @new = newE164 }, source = "support" },
            cancellationToken);
        await audit.RecordAsync(
            AuditActions.USER_PHONE_CHANGED,
            user with { Username = username ?? user.Username },
            new { phone = new { old = previousE164, @new = newE164 }, source = "support", notice },
            cancellationToken,
            events: events);

        // Старые сессии открыты по старому номеру: завершаем и отзываем их токены.
        UnitResult<Error> signedOut = await revoker.EndAllSessionsAsync(userId, cancellationToken);
        if (signedOut.IsFailure)
        {
            LogSessionsNotEnded(logger, userId, signedOut.Error.GetMessage());
            return signedOut.Error;
        }

        return await getUser.Handle(userId, onlyCustomers: false, cancellationToken);
    }

    // Письмо — «по возможности»: смена уже сделана, сбой уходит в лог и метрику. Итог попадает в запись журнала: email, no_email или failed.
    private async Task<string> NotifyAsync(IdentityUser user, string login, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(user.Email) || !user.EmailVerified)
        {
            AuthMetrics.SupportNotice("no_email");
            return "no_email";
        }

        Result<string, Error> sent = await notices.PhoneChangedAsync(user.Id, PhoneNumbers.Mask(login), cancellationToken);
        if (sent.IsSuccess && string.Equals(sent.Value, "email", StringComparison.Ordinal))
        {
            AuthMetrics.SupportNotice("email");
            return "email";
        }

        AuthMetrics.SupportNotice("failed");
        LogNoticeFailed(logger, user.Id, sent.IsFailure ? sent.Error.GetMessage() : sent.Value);
        return "failed";
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Phone change notice for user {UserId} was not sent: {Error}")]
    private static partial void LogNoticeFailed(ILogger logger, Guid userId, string error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Sessions of user {UserId} were not ended after a phone change by support: {Error}")]
    private static partial void LogSessionsNotEnded(ILogger logger, Guid userId, string error);
}
