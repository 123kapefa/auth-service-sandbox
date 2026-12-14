using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using AuthService.Core.Authorization;
using AuthService.Core.Features.Admin;
using AuthService.Core.Features.Admin.UseCases.AppUserRoles;
using AuthService.Core.Features.Installation;
using AuthService.Domain.AuditLog;
using AuthService.Domain.Invitations;
using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.Options;
using PlatformAuth;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Invitations;

/// <summary>Приглашение и его ссылка: токен знает только тот, кто создал приглашение (в базе — хеш).</summary>
public sealed record IssuedInvitation(Invitation Invitation, string Token);

/// <summary>
/// Приглашения сотрудников в приложение (14.7), сторона админки: создать, список, отозвать, отправить заново.
/// Роли в приглашении — только в пределах собственных прав приглашающего (как при выдаче роли в «Пользователях приложения»); выдача ролей
/// с управлением ролями требует недавнего входа. Сервис ссылку не рассылает: письма и SMS по произвольному адресу плагин Keycloak пока не
/// умеет (только существующему пользователю), поэтому ссылка показывается приглашающему один раз и он передаёт её сам.
/// </summary>
public sealed class InvitationsHandler(
    IInvitationStore store,
    IValidator<CreateInvitationRequest> validator,
    AppCatalog catalog,
    IIdentityAdmin identityAdmin,
    OwnRights ownRights,
    IStaffDirectory staffDirectory,
    IOptions<InstallationOptions> installation,
    AdminAudit audit,
    IOptions<InvitationOptions> options,
    TimeProvider timeProvider)
{
    /// <summary>Сколько приглашений приложения показывает список.</summary>
    public const int LIST_LIMIT = 200;

    /// <summary>Роли приложения, в которые можно пригласить (для формы): те же, что видит выдающий роли, но по праву приглашений, а не roles.manage.</summary>
    public async Task<Result<IReadOnlyList<AssignableRoleResponse>, Error>> RolesAsync(string clientId, CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<AppRole>, Error> roles = await catalog.LoadAsync(clientId, cancellationToken);
        if (roles.IsFailure)
        {
            return roles.Error;
        }

        Dictionary<string, string?> byName = roles.Value.Where(AppCatalog.IsRole).ToDictionary(role => role.Name, role => role.Description, StringComparer.Ordinal);
        return Result.Success<IReadOnlyList<AssignableRoleResponse>, Error>([.. StaffRoles.Sort(byName.Keys).Select(name => new AssignableRoleResponse(name, byName[name]))]);
    }

    public async Task<Result<IReadOnlyList<InvitationResponse>, Error>> ListAsync(string clientId, CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<AppRole>, Error> roles = await catalog.LoadAsync(clientId, cancellationToken);
        if (roles.IsFailure)
        {
            return roles.Error;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        IReadOnlyList<Invitation> invitations = await store.ListAsync(clientId, LIST_LIMIT, cancellationToken);
        return Result.Success<IReadOnlyList<InvitationResponse>, Error>([.. invitations.Select(invitation => ToResponse(invitation, now))]);
    }

    public async Task<Result<IssuedInvitation, Error>> CreateAsync(
        CurrentUser caller,
        string clientId,
        CreateInvitationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);

        if (installation.Value.IsStaff)
        {
            return AdminErrors.StaffRolesOnServer(); // во входе сотрудников приглашений на роли нет: коллег приглашают в проектах
        }

        ValidationResult validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return validation.ToError();
        }

        _ = CreateInvitationRequestValidator.TryParseChannel(request.Channel, out InvitationChannel channel);
        string address = Invitation.NormalizeAddress(channel, request.Address!);

        Result<IReadOnlyList<string>, Error> roles = await ResolveRolesAsync(caller, clientId, request.Roles!, cancellationToken);
        if (roles.IsFailure)
        {
            return roles.Error;
        }

        // Проект со входом сотрудников (19.6): коллеге нужен рабочий аккаунт в staff — просим завести его до создания приглашения, без него ссылка бесполезна.
        UnitResult<Error> account = await EnsureStaffAccountAsync(channel, address, cancellationToken);
        if (account.IsFailure)
        {
            return account.Error;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        if (await store.FindPendingAsync(clientId, channel, address, cancellationToken) is { } pending)
        {
            if (pending.ExpiresAt > now)
            {
                return InvitationErrors.AlreadyPending();
            }

            // Прежнее приглашение просрочено, но в базе всё ещё «ожидает» и занимает адрес: освобождаем.
            if (await store.TryExpireAsync(pending.Id, now, cancellationToken))
            {
                AuthMetrics.InvitationResult("expired");
            }
        }

        TimeSpan lifetime = Lifetime(request.ExpiresInDays);
        string token = Invitation.NewToken();
        Invitation invitation = Invitation.Create(
            now, clientId, roles.Value, channel, address, Invitation.Hash(token), lifetime, caller.Id, caller.Phone);
        if (!await store.AddAsync(invitation, cancellationToken))
        {
            return InvitationErrors.AlreadyPending(); // два создания одновременно: второе упёрлось в уникальный индекс
        }

        AuthMetrics.InvitationResult("created");
        await audit.RecordAsync(
            AuditActions.INVITATION_CREATED,
            AuditActions.INVITATION_OBJECT,
            invitation.Id,
            address,
            new { app = clientId, roles = roles.Value, channel = channel.ToString().ToLowerInvariant(), expiresAt = invitation.ExpiresAt },
            cancellationToken,
            clientId);
        return new IssuedInvitation(invitation, token);
    }

    /// <summary>Новая ссылка: прежняя перестаёт работать, срок отсчитывается заново. Права приглашающего проверяются ещё раз — у того, кто отправляет.</summary>
    public async Task<Result<IssuedInvitation, Error>> ResendAsync(CurrentUser caller, string clientId, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);

        Result<Invitation, Error> found = await FindAsync(clientId, id, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error;
        }

        Invitation invitation = found.Value;
        if (invitation.Status is InvitationStatus.Accepted or InvitationStatus.Revoked)
        {
            return InvitationErrors.NotPending();
        }

        Result<IReadOnlyList<string>, Error> roles = await ResolveRolesAsync(caller, clientId, invitation.Roles, cancellationToken);
        if (roles.IsFailure)
        {
            return roles.Error;
        }

        UnitResult<Error> account = await EnsureStaffAccountAsync(invitation.Channel, invitation.Address, cancellationToken);
        if (account.IsFailure)
        {
            return account.Error;
        }

        string token = Invitation.NewToken();
        DateTimeOffset now = timeProvider.GetUtcNow();
        if (!await store.TryRenewAsync(id, Invitation.Hash(token), now + Lifetime(null), cancellationToken))
        {
            // Принято или отозвано между чтением и обновлением, либо на этот адрес успели создать другое приглашение.
            return (await store.FindAsync(id, cancellationToken))?.Status is InvitationStatus.Pending or InvitationStatus.Expired
                ? InvitationErrors.AlreadyPending()
                : InvitationErrors.NotPending();
        }

        Invitation renewed = await store.FindAsync(id, cancellationToken) ?? invitation;
        AuthMetrics.InvitationResult("created");
        await audit.RecordAsync(
            AuditActions.INVITATION_RESENT,
            AuditActions.INVITATION_OBJECT,
            id,
            invitation.Address,
            new { app = clientId, roles = invitation.Roles, expiresAt = renewed.ExpiresAt },
            cancellationToken,
            clientId);
        return new IssuedInvitation(renewed, token);
    }

    /// <summary>Отозвать: ссылка перестаёт работать сразу. Повторный отзыв ничего не меняет.</summary>
    public async Task<Result<InvitationResponse, Error>> RevokeAsync(string clientId, Guid id, CancellationToken cancellationToken)
    {
        Result<Invitation, Error> found = await FindAsync(clientId, id, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        if (found.Value.Status == InvitationStatus.Revoked)
        {
            return ToResponse(found.Value, now);
        }

        if (!await store.TryRevokeAsync(id, now, cancellationToken))
        {
            // Принято (или просрочено и закрыто) раньше, чем мы отозвали: отозвать нечего.
            Invitation? current = await store.FindAsync(id, cancellationToken);
            return current?.Status == InvitationStatus.Revoked ? ToResponse(current, now) : InvitationErrors.NotPending();
        }

        AuthMetrics.InvitationResult("revoked");
        await audit.RecordAsync(
            AuditActions.INVITATION_REVOKED,
            AuditActions.INVITATION_OBJECT,
            id,
            found.Value.Address,
            new { app = clientId, roles = found.Value.Roles },
            cancellationToken,
            clientId);
        Invitation revoked = await store.FindAsync(id, cancellationToken) ?? found.Value;
        return ToResponse(revoked, now);
    }

    public static InvitationResponse ToResponse(Invitation invitation, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        return new InvitationResponse(
            invitation.Id,
            invitation.ClientId,
            invitation.Roles,
            invitation.Channel.ToString().ToLowerInvariant(),
            invitation.Address,
            invitation.StatusAt(now).ToString().ToLowerInvariant(),
            invitation.CreatedAt,
            invitation.ExpiresAt,
            invitation.InvitedBy,
            invitation.InvitedByName,
            invitation.AcceptedAt);
    }

    private async Task<Result<Invitation, Error>> FindAsync(string clientId, Guid id, CancellationToken cancellationToken)
    {
        Invitation? invitation = await store.FindAsync(id, cancellationToken);
        // Приглашение другого приложения не показываем: админ приложения видит только своё.
        return invitation is null || !string.Equals(invitation.ClientId, clientId, StringComparison.Ordinal)
            ? InvitationErrors.NotFound()
            : invitation;
    }

    private TimeSpan Lifetime(int? days) => TimeSpan.FromDays(days ?? options.Value.DefaultDays);

    /// <summary>
    /// Роли существуют в приложении, а права в них — в пределах собственных прав приглашающего (OwnRights); выдача ролей с управлением ролями — только после
    /// недавнего входа. Возвращает имена ролей так, как они записаны в приложении, без повторов.
    /// </summary>
    private async Task<Result<IReadOnlyList<string>, Error>> ResolveRolesAsync(
        CurrentUser caller,
        string clientId,
        IReadOnlyList<string> requested,
        CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<AppRole>, Error> catalogRoles = await catalog.LoadAsync(clientId, cancellationToken);
        if (catalogRoles.IsFailure)
        {
            return catalogRoles.Error;
        }

        string[] names = [.. catalogRoles.Value.Where(AppCatalog.IsRole).Select(role => role.Name)];
        string[] unknown = [.. requested.Where(name => !names.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase))];
        if (unknown.Length > 0)
        {
            return AdminErrors.UnknownRoles(unknown);
        }

        IReadOnlyList<string> roles = StaffRoles.Sort(
            requested.Select(name => names.First(role => string.Equals(role, name.Trim(), StringComparison.OrdinalIgnoreCase))).Distinct(StringComparer.Ordinal));

        HashSet<string> permissions = new(StringComparer.Ordinal);
        foreach (string role in roles)
        {
            Result<IReadOnlyList<string>, Error> composites = await identityAdmin.GetRoleCompositesFreshAsync(clientId, role, cancellationToken);
            if (composites.IsFailure)
            {
                return composites.Error;
            }

            permissions.UnionWith(composites.Value);
        }

        Result<string[], Error> missing = await ownRights.MissingAsync(caller.Id, caller.Permissions, clientId, permissions, cancellationToken);
        if (missing.IsFailure)
        {
            return missing.Error;
        }

        if (missing.Value.Length > 0)
        {
            return AdminErrors.RoleAboveOwnRights(missing.Value);
        }

        if (permissions.Overlaps(UserRolesHandler.PrivilegedPermissions)
            && (caller.AuthenticatedAt is not { } loggedIn || timeProvider.GetUtcNow() - loggedIn > UserRolesHandler.RecentLogin))
        {
            return AdminErrors.ReauthenticationRequired();
        }

        return Result.Success<IReadOnlyList<string>, Error>(roles);
    }

    private Task<UnitResult<Error>> EnsureStaffAccountAsync(InvitationChannel channel, string address, CancellationToken cancellationToken) =>
        installation.Value.StaffLogin
            ? staffDirectory.EnsureColleagueAccountAsync(channel == InvitationChannel.Email ? "email" : "phone", address, cancellationToken)
            : Task.FromResult(UnitResult.Success<Error>());
}
