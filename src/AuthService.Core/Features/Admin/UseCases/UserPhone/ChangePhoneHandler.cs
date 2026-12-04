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
/// номер настоящий (E.164, длина по стране — PhoneNumbers и PhoneCountries), из страны, куда проект отправляет коды, другой, не занят другим аккаунтом, не чаще раза в сутки. Вместо кода на новый номер — подтверждение админа
/// (повторный ввод в окне) и недавний вход: смена номера — это смена логина и адреса кодов, украденная сессия админа не должна уводить чужие аккаунты.
/// Сам себе номер менять нельзя — для этого кабинет. Сотруднику (у кого есть роли в приложении) — тоже: подконтрольный номер на служебном аккаунте — это
/// вход под ним по коду; сотрудник меняет номер сам, а «за него» — процедура вне сервиса (консоль Keycloak). Менеджер и админ видят в этом действии только покупателей.
/// <para>
/// Что происходит: логин-номер и атрибут phone меняются (phone_changed_at и phone_previous — как у плагина), письмо на подтверждённую почту человека (нет её —
/// без письма), запись в журнал (прежний и новый номер — это журнал админа; в логи и метки они не попадают), событие
/// user.phone_changed подписчикам с source=support, все сессии человека завершаются (старые токены отзываются сразу). Итог письма и завершения сессий
/// возвращается в ответе (notice, sessionsEnded) и пишется в журнал: сбой письма или завершения сессий — не ошибка, смена уже сделана; если сессии не
/// завершились, ответ несёт sessionsEnded=false, повторить можно «Выйти везде».
/// </para>
/// <para>
/// Известное ограничение: у аккаунта с логином-почтой меняется только атрибут phone, и проверка занятости номера и запись — не одна атомарная операция
/// (Keycloak не держит уникальность атрибута): два одновременных запроса с одним номером на разные аккаунты могут оба пройти. У логина-номера уникальность держит
/// Keycloak (409 → users.phone_taken).
/// </para>
/// </summary>
public sealed partial class ChangePhoneHandler(
    IIdentityAdmin identityAdmin,
    IProjectCodes projectCodes,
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

    public async Task<Result<ChangePhoneResponse, Error>> HandleAsync(
        RoleChangeActor actor,
        Guid userId,
        ChangePhoneRequest request,
        CancellationToken cancellationToken)
    {
        Result<ChangePhoneResponse, Error> result = await ChangeAsync(actor, userId, request, cancellationToken);
        AuthMetrics.SupportAction(
            METRIC_ACTION,
            result.IsSuccess ? result.Value.SessionsEnded ? "ok" : "partial" : result.Error.Type == ErrorType.FAILURE ? "error" : "refused");
        return result;
    }

    private async Task<Result<ChangePhoneResponse, Error>> ChangeAsync(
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

        // Только аккаунты без ролей в приложении (покупатели): как у менеджера в блокировке — тот же механизм AdminTargets, но сообщение про номер.
        Result<IdentityUser, Error> found = await targets.FindAsync(userId, onlyCustomers: true, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error.Messages.Any(message => string.Equals(message.Code, AdminErrors.STAFF_FORBIDDEN, StringComparison.Ordinal))
                ? AdminErrors.StaffPhoneForbidden()
                : found.Error;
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

        // Страна — по странам кодов проекта, как у плагина (PhoneChangeRules): номер, на который код не уйдёт, не подтвердить. Плагин кодов недоступен — проверку пропускаем:
        // это защита от ошибки админа, не от обхода, а смена всё равно упрётся в Keycloak.
        Result<ProjectCodes, Error> codes = await projectCodes.GetAsync(cancellationToken);
        if (codes.IsSuccess && !PhoneCountries.CodeCountryAllowed(login, codes.Value.Settings.Countries))
        {
            return AdminErrors.PhoneCountryNotAllowed();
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

        // Старые сессии открыты по старому номеру: завершаем и отзываем их токены. Сбой — не ошибка: смена уже сделана, итог — в ответе и в журнале.
        UnitResult<Error> signedOut = await revoker.EndAllSessionsAsync(userId, cancellationToken);
        bool sessionsEnded = signedOut.IsSuccess;
        if (!sessionsEnded)
        {
            LogSessionsNotEnded(logger, userId, signedOut.Error.GetMessage());
        }

        IReadOnlyList<OutboxEvent> events = await userEvents.TryBuildAsync(
            EventTypes.USER_PHONE_CHANGED,
            userId,
            null,
            new { phone = new { old = previousE164, @new = newE164 }, source = "support" },
            cancellationToken);
        await audit.RecordAsync(
            AuditActions.USER_PHONE_CHANGED,
            user with { Username = username ?? user.Username },
            new { phone = new { old = previousE164, @new = newE164 }, source = "support", notice, sessionsEnded },
            cancellationToken,
            events: events);

        Result<UserDetailResponse, Error> card = await getUser.Handle(userId, onlyCustomers: false, cancellationToken);
        return card.IsFailure ? card.Error : new ChangePhoneResponse(card.Value, notice, sessionsEnded);
    }

    // Письмо — «по возможности»: смена уже сделана, сбой уходит в лог и метрику. Итог попадает в ответ и в запись журнала: email, no_email или failed.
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

    [LoggerMessage(Level = LogLevel.Error, Message = "Sessions of user {UserId} were not ended after a phone change by support (change is done): {Error}")]
    private static partial void LogSessionsNotEnded(ILogger logger, Guid userId, string error);
}
