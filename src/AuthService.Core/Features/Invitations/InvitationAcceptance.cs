using System.Diagnostics;
using System.Text.Json;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Admin;
using AuthService.Core.Features.Admin.UseCases.AppUserRoles;
using AuthService.Core.Authorization;
using AuthService.Domain.AuditLog;
using AuthService.Domain.Invitations;
using CSharpFunctionalExtensions;
using AuthService.Core.Features.Installation;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using SharedKernel;

namespace AuthService.Core.Features.Invitations;

/// <summary>
/// Приглашение сотрудника, сторона приглашённого (14.7). Ссылку сначала открывают (<see cref="OpenAsync"/>: токен, статус, срок), затем человек входит
/// обычным входом Keycloak (PKCE; нет аккаунта — регистрация или вход по коду), и после входа приглашение принимается (<see cref="AcceptAsync"/>):
/// подтверждённый адрес человека должен совпасть с адресом приглашения, затем роли выдаются тем же механизмом, что и в админке.
/// <para>
/// Порядок принятия: проверка адреса (чужой аккаунт приглашение не сжигает) → атомарное «ожидает → принято» (два одновременных принятия — победитель один) →
/// выдача ролей → запись в журнал и событие <c>invitation.accepted</c> одной транзакцией. Выдать роли не удалось (роль удалили, Keycloak недоступен) — приглашение
/// возвращается в «ожидает»: ссылка не сгорает зря.
/// </para>
/// Правило «нельзя выдать выше собственных прав» проверено при создании приглашения (на тот момент): к принятию пригласивший мог уйти, а выданное им
/// обещание остаётся в силе. Роль, которой уже нет, не выдаётся.
/// </summary>
public sealed partial class InvitationAcceptance(
    IInvitationStore store,
    IIdentityAdmin identityAdmin,
    UserAppRoles userRoles,
    UserRolesHandler roleChanges,
    IOptions<InstallationOptions> installation,
    IAuditLog log,
    TimeProvider timeProvider,
    ILogger<InvitationAcceptance> logger)
{
    /// <summary>Тип события для получателей (вебхуки, брокер): приглашённый принял приглашение и получил роли.</summary>
    public const string ACCEPTED_EVENT = "invitation.accepted";

    private const int MAX_TOKEN_LENGTH = 100;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>Открыта ссылка: приглашение действует. Токен — только здесь и в хеше; ни в журнал, ни в ответ он не попадает.</summary>
    public async Task<Result<Invitation, Error>> OpenAsync(string? token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(token) || token.Length > MAX_TOKEN_LENGTH)
        {
            return InvitationErrors.NotFound();
        }

        Invitation? invitation = await store.FindByTokenHashAsync(Invitation.Hash(token), cancellationToken);
        if (invitation is null)
        {
            return InvitationErrors.NotFound();
        }

        UnitResult<Error> usable = await UsableAsync(invitation, cancellationToken);
        return usable.IsFailure ? usable.Error : invitation;
    }

    /// <summary>После входа: принять приглашение и выдать роли. Идемпотентно для того же человека: повтор ничего не делает.</summary>
    public async Task<UnitResult<Error>> AcceptAsync(Guid invitationId, string accessToken, CancellationToken cancellationToken)
    {
        if (Subject(accessToken) is not { } userId)
        {
            return InvitationErrors.NotFound();
        }

        Invitation? invitation = await store.FindAsync(invitationId, cancellationToken);
        if (invitation is null)
        {
            return InvitationErrors.NotFound();
        }

        // Уже принято этим же человеком (повторный вход по той же ссылке, двойной callback) — готово.
        if (invitation.Status == InvitationStatus.Accepted && invitation.AcceptedBy == userId)
        {
            return UnitResult.Success<Error>();
        }

        UnitResult<Error> usable = await UsableAsync(invitation, cancellationToken);
        if (usable.IsFailure)
        {
            return usable;
        }

        Result<IdentityUser, Error> user = await identityAdmin.GetUserAsync(userId, cancellationToken);
        if (user.IsFailure)
        {
            return user.Error;
        }

        if (!user.Value.Enabled)
        {
            return InvitationErrors.Blocked();
        }

        UnitResult<Error> address = installation.Value.StaffLogin ? CheckStaffAddress(invitation, user.Value) : CheckAddress(invitation, user.Value);
        if (address.IsFailure)
        {
            return address;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        if (!await store.TryAcceptAsync(invitation.Id, userId, now, cancellationToken))
        {
            return await LostRaceAsync(invitation.Id, userId, cancellationToken);
        }

        UnitResult<Error> granted;
        try
        {
            granted = await GrantAsync(invitation, userId, now, cancellationToken);
        }
#pragma warning disable CA1031 // любой сбой выдачи (Keycloak недоступен, исключение клиента): приглашение нужно вернуть в ожидание и пробросить ошибку дальше
        catch (Exception)
#pragma warning restore CA1031
        {
            await store.TryReopenAsync(invitation.Id, userId, CancellationToken.None);
            throw;
        }

        if (granted.IsFailure)
        {
            await store.TryReopenAsync(invitation.Id, userId, CancellationToken.None); // роли не выданы — ссылка не сгорает
            return granted;
        }

        AuthMetrics.InvitationResult("accepted");
        await RecordAcceptedAsync(invitation, user.Value, now, cancellationToken);
        return UnitResult.Success<Error>();
    }

    /// <summary>Приглашение должно ожидать и не быть просроченным; просроченное закрывается (и считается) один раз.</summary>
    private async Task<UnitResult<Error>> UsableAsync(Invitation invitation, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        switch (invitation.StatusAt(now))
        {
            case InvitationStatus.Pending:
                return UnitResult.Success<Error>();
            case InvitationStatus.Accepted:
                return InvitationErrors.AlreadyUsed();
            case InvitationStatus.Revoked:
                return InvitationErrors.Revoked();
            default:
                if (invitation.Status == InvitationStatus.Pending && await store.TryExpireAsync(invitation.Id, now, cancellationToken))
                {
                    AuthMetrics.InvitationResult("expired");
                }

                return InvitationErrors.Expired();
        }
    }

    // Подтверждённый адрес: почта — только с emailVerified; номер в сервисе подтверждается кодом при входе или регистрации (атрибут phone).
    /// <summary>
    /// Проект со входом сотрудников (19.6): принимает только рабочий аккаунт, а адрес берёт из токена staff (атрибуты <c>staff_*</c>, их ставит только синхронизация провайдера):
    /// подпись staff и есть доказательство, что адрес подтверждён кодом при входе. Почта и номер самого аккаунта проекта в расчёт не идут.
    /// </summary>
    private static UnitResult<Error> CheckStaffAddress(Invitation invitation, IdentityUser user)
    {
        string? confirmed = invitation.Channel == InvitationChannel.Email
            ? (user.StaffEmailVerified ? user.StaffEmail : null)
            : user.StaffPhone;
        if (string.IsNullOrWhiteSpace(confirmed))
        {
            return InvitationErrors.AddressNotConfirmed();
        }

        return string.Equals(Invitation.NormalizeAddress(invitation.Channel, confirmed), invitation.Address, StringComparison.Ordinal)
            ? UnitResult.Success<Error>()
            : InvitationErrors.AddressMismatch();
    }

    private static UnitResult<Error> CheckAddress(Invitation invitation, IdentityUser user)
    {
        string? confirmed = invitation.Channel == InvitationChannel.Email
            ? (user.EmailVerified ? user.Email : null)
            : user.Phone;
        if (string.IsNullOrWhiteSpace(confirmed))
        {
            return InvitationErrors.AddressNotConfirmed();
        }

        return string.Equals(Invitation.NormalizeAddress(invitation.Channel, confirmed), invitation.Address, StringComparison.Ordinal)
            ? UnitResult.Success<Error>()
            : InvitationErrors.AddressMismatch();
    }

    // Другой экземпляр или другой вход успел раньше: если приняли этим же человеком — всё хорошо, иначе — состояние, в котором приглашение теперь.
    private async Task<UnitResult<Error>> LostRaceAsync(Guid id, Guid userId, CancellationToken cancellationToken)
    {
        Invitation? current = await store.FindAsync(id, cancellationToken);
        if (current is null)
        {
            return InvitationErrors.NotFound();
        }

        if (current.Status == InvitationStatus.Accepted && current.AcceptedBy == userId)
        {
            return UnitResult.Success<Error>();
        }

        return await UsableAsync(current, cancellationToken) is { IsFailure: true } unusable ? unusable : InvitationErrors.AlreadyUsed();
    }

    // Роли приглашения добавляются к уже выданным: ChangeAsync задаёт ровно набор, поэтому берём выданное сейчас и объединяем.
    private async Task<UnitResult<Error>> GrantAsync(Invitation invitation, Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Result<UserRoles, Error> current = await userRoles.LoadAsync(userId, invitation.ClientId, cancellationToken);
        if (current.IsFailure)
        {
            return current.Error;
        }

        string[] wanted = [.. current.Value.Assigned.Union(invitation.Roles, StringComparer.OrdinalIgnoreCase)];

        // Выдаёт сервис по приглашению, а не человек: права проверены при создании приглашения, поэтому «выдающий» — служебный, с roles.manage
        // (OwnRights его не ограничивает), без личности (self-проверка не мешает), вход «только что» (недавний вход для привилегированных ролей).
        RoleChangeActor system = new(null, now, new HashSet<string>([AuthServicePermissions.Roles.MANAGE], StringComparer.Ordinal));
        return await roleChanges.ChangeAsync(system, invitation.ClientId, userId, wanted, cancellationToken);
    }

    // Журнал и событие — одной транзакцией. «По возможности», как остальной журнал: сбой записи не отменяет принятие (роли выданы), он считается и уходит в лог.
    private async Task RecordAcceptedAsync(Invitation invitation, IdentityUser user, DateTimeOffset now, CancellationToken cancellationToken)
    {
        string payload = JsonSerializer.Serialize(
            new
            {
                invitationId = invitation.Id,
                app = invitation.ClientId,
                userId = user.Id,
                roles = invitation.Roles,
                invitedBy = invitation.InvitedBy,
                acceptedAt = now,
            },
            _json);
        AuditEntry entry = AuditEntry.Create(
            now,
            AuditActions.INVITATION_ACCEPTED,
            AuditActions.INVITATION_OBJECT,
            invitation.Id,
            user.Username,
            JsonSerializer.Serialize(new { app = invitation.ClientId, roles = invitation.Roles, invitedBy = invitation.InvitedBy, userId = user.Id }, _json),
            user.Id,
            user.Phone,
            null,
            Activity.Current?.TraceId.ToString(),
            invitation.ClientId);
        try
        {
            await log.RecordAsync(entry, [new OutboxEvent(ACCEPTED_EVENT, $"user:{user.Id}", payload)], cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AuthMetrics.AuditWriteFailed();
            LogNotRecorded(logger, invitation.Id, exception);
        }
    }

    private static Guid? Subject(string accessToken)
    {
        try
        {
            return Guid.TryParse(new JsonWebTokenHandler().ReadJsonWebToken(accessToken).Subject, out Guid id) ? id : null;
        }
        catch (ArgumentException)
        {
            return null; // не JWT
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Invitation {InvitationId} acceptance was not recorded")]
    private static partial void LogNotRecorded(ILogger logger, Guid invitationId, Exception exception);
}
