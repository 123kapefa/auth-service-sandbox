using AuthService.Core.Features.Installation;
using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using AuthService.Core.Authorization;
using AuthService.Core.Features.Events;
using AuthService.Domain.AuditLog;
using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.Options;
using PlatformAuth;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.AppUserRoles;

/// <summary>
/// Кто меняет роли: id, когда вошёл (auth_time) и права из его токена в активном режиме. Права нужны только выдаче ролей
/// (нельзя выдать роль выше собственных прав); остальным действиям они не важны, поэтому по умолчанию пусты.
/// </summary>
public sealed record RoleChangeActor(Guid? Id, DateTimeOffset? AuthenticatedAt, IReadOnlySet<string>? Permissions = null)
{
    public static RoleChangeActor From(CurrentUser caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return new RoleChangeActor(caller.Id, caller.AuthenticatedAt, caller.Permissions);
    }
}

/// <summary>
/// Роли пользователя в приложении: сколько угодно ролей, роль = режим. Выдача роли с управлением ролями
/// (users.roles.manage, roles.manage) — только после недавнего входа. Свои роли менять нельзя. Роли изменились —
/// умный рефреш (а не выход, как в боевом сервисе): старые токены сразу не принимаются, клиент обновляет их без
/// перелогина; недоступный теперь (или не выбранный) активный режим — роль по умолчанию, а без неё — первая роль.
/// </summary>
public sealed class UserRolesHandler(
    IIdentityAdmin identityAdmin,
    UserAppRoles userRoles,
    IValidator<SetUserRolesRequest> validator,
    IOptions<JwtAuthenticationOptions> authentication,
    AccessChanges accessChanges,
    AdminAudit audit,
    OwnRights ownRights,
    StaffOnlyRule staffOnly,
    IOptions<InstallationOptions> installation,
    TimeProvider timeProvider,
    UserEvents userEvents)
{
    /// <summary>Сколько после входа можно выдавать роли с управлением ролями без повторного входа.</summary>
    public static readonly TimeSpan RecentLogin = TimeSpan.FromMinutes(PlatformAuth.StepUpOptions.DEFAULT_RECENT_MINUTES);

    /// <summary>Права, с которыми роль раздаёт права: её выдача требует недавнего входа.</summary>
    public static IReadOnlyList<string> PrivilegedPermissions { get; } = [AuthServicePermissions.Users.MANAGE_ROLES, AuthServicePermissions.Roles.MANAGE];

    public async Task<Result<UserRolesResponse, Error>> GetAsync(string clientId, Guid userId, CancellationToken cancellationToken)
    {
        Result<IdentityUser, Error> user = await identityAdmin.GetUserAsync(userId, cancellationToken);
        if (user.IsFailure)
        {
            return user.Error;
        }

        Result<UserRoles, Error> roles = await userRoles.LoadAsync(userId, clientId, cancellationToken);
        if (roles.IsFailure)
        {
            return roles.Error;
        }

        Dictionary<string, string?> catalog = roles.Value.Catalog.Where(AppCatalog.IsRole).ToDictionary(role => role.Name, role => role.Description, StringComparer.Ordinal);
        AssignableRoleResponse[] assignable =
        [
            .. StaffRoles.Sort(catalog.Keys.Except(roles.Value.Defaults, StringComparer.Ordinal))
                .Select(name => new AssignableRoleResponse(name, catalog[name])),
        ];
        return new UserRolesResponse(
            userId, roles.Value.Assigned, roles.Value.Defaults, roles.Value.Modes, ActiveMode(clientId, user.Value), roles.Value.HasAccess, assignable);
    }

    public async Task<Result<UserRolesResponse, Error>> SetAsync(
        RoleChangeActor actor,
        string clientId,
        Guid userId,
        SetUserRolesRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        ValidationResult validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return validation.ToError();
        }

        UnitResult<Error> changed = await ChangeAsync(actor, clientId, userId, request.Roles!, cancellationToken);
        return changed.IsFailure ? changed.Error : await GetAsync(clientId, userId, cancellationToken);
    }

    /// <summary>Выданные роли — ровно эти (роли по умолчанию в списке ничего не меняют).</summary>
    public async Task<UnitResult<Error>> ChangeAsync(
        RoleChangeActor actor,
        string clientId,
        Guid userId,
        IReadOnlyCollection<string> names,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(names);

        if (installation.Value.IsStaff)
        {
            return AdminErrors.StaffRolesOnServer(); // вход сотрудников: роли в нём — только команда на сервере
        }

        if (actor.Id == userId)
        {
            return AdminErrors.SelfRole();
        }

        Result<IdentityUser, Error> user = await identityAdmin.GetUserAsync(userId, cancellationToken);
        if (user.IsFailure)
        {
            return user.Error;
        }

        Result<UserRoles, Error> roles = await userRoles.LoadAsync(userId, clientId, cancellationToken);
        if (roles.IsFailure)
        {
            return roles.Error;
        }

        string[] unknown = [.. names.Where(name => roles.Value.Find(name) is null)];
        if (unknown.Length > 0)
        {
            return AdminErrors.UnknownRoles(unknown);
        }

        IReadOnlyList<string> wanted = StaffRoles.Sort(names.Select(name => roles.Value.Find(name)!).Except(roles.Value.Defaults, StringComparer.Ordinal));
        string[] grant = [.. wanted.Except(roles.Value.Assigned, StringComparer.Ordinal)];
        string[] revoke = [.. roles.Value.Assigned.Except(wanted, StringComparer.Ordinal)];

        // Защищённому владельцу другой админ не снимает роли сервиса входа (admin проекта): так владельца не вытеснить. Выдать роль (в том числе в новом
        // приложении) можно: свои роли владелец менять не может, поэтому выдавать их должны другие. Роли других приложений тоже снимаются: они не дают власти над проектом.
        if (user.Value.OwnerProtected && revoke.Length > 0 && string.Equals(clientId, authentication.Value.Audience, StringComparison.Ordinal))
        {
            return AdminErrors.OwnerProtected();
        }

        if (grant.Length == 0 && revoke.Length == 0)
        {
            return UnitResult.Success<Error>(); // уже такие роли
        }

        Result<IReadOnlySet<string>, Error> granted = await PermissionsOfAsync(clientId, grant, cancellationToken);
        if (granted.IsFailure)
        {
            return granted.Error;
        }

        Result<IReadOnlySet<string>, Error> revoked = await PermissionsOfAsync(clientId, revoke, cancellationToken);
        if (revoked.IsFailure)
        {
            return revoked.Error;
        }

        // Права управления — только рабочему аккаунту (19.5): обычному аккаунту проекта такую роль не выдать.
        UnitResult<Error> staffAccount = await staffOnly.CheckGrantAsync(userId, granted.Value, cancellationToken);
        if (staffAccount.IsFailure)
        {
            return staffAccount;
        }

        // Нельзя выдать (и снять) роль, в которой есть права, которых нет у самого выдающего: иначе обладатель
        // users.roles.manage выдал бы admin — второму аккаунту или кому угодно — или забрал бы его у настоящего админа.
        UnitResult<Error> withinOwn = await WithinOwnRightsAsync(actor, clientId, new HashSet<string>(granted.Value.Union(revoked.Value), StringComparer.Ordinal), cancellationToken);
        if (withinOwn.IsFailure)
        {
            return withinOwn;
        }

        bool privileged = granted.Value.Overlaps(PrivilegedPermissions);
        if (privileged && (actor.AuthenticatedAt is not { } loggedIn || timeProvider.GetUtcNow() - loggedIn > RecentLogin))
        {
            return AdminErrors.ReauthenticationRequired();
        }

        UnitResult<Error> applied = await ApplyAsync(clientId, user.Value, grant, revoke, StaffRoles.Sort(roles.Value.Defaults.Concat(wanted)), roles.Value.Defaults, cancellationToken);
        if (applied.IsFailure)
        {
            return applied;
        }

        // Событие несёт и что изменилось, и что стало: получателю не нужно спрашивать роли заново (но он может — роли в Keycloak уже новые).
        IReadOnlyList<OutboxEvent> events = await userEvents.TryBuildAsync(
            EventTypes.USER_ROLES_CHANGED, userId, clientId, new { app = clientId, roles = wanted, granted = grant, revoked = revoke }, cancellationToken);
        await audit.RecordAsync(
            AuditActions.USER_ROLE_CHANGED,
            user.Value,
            new { app = clientId, role = new { old = StaffRoles.Describe(roles.Value.Assigned), @new = StaffRoles.Describe(wanted) } },
            cancellationToken,
            clientId,
            events);
        return UnitResult.Success<Error>();
    }

    // Права в составе выдаваемых ролей (без повторов).
    private async Task<Result<IReadOnlySet<string>, Error>> PermissionsOfAsync(string clientId, IEnumerable<string> grant, CancellationToken cancellationToken)
    {
        HashSet<string> permissions = new(StringComparer.Ordinal);
        foreach (string role in grant)
        {
            Result<IReadOnlyList<string>, Error> composites = await identityAdmin.GetRoleCompositesFreshAsync(clientId, role, cancellationToken);
            if (composites.IsFailure)
            {
                return composites.Error;
            }

            permissions.UnionWith(composites.Value);
        }

        return permissions;
    }

    // Нельзя выдать и снять роль выше собственных прав (OwnRights): иначе обладатель users.roles.manage без roles.manage выдал бы
    // admin второму аккаунту или забрал бы его у настоящего админа.
    private async Task<UnitResult<Error>> WithinOwnRightsAsync(RoleChangeActor actor, string clientId, IReadOnlySet<string> touched, CancellationToken cancellationToken)
    {
        Result<string[], Error> missing = await ownRights.MissingAsync(actor.Id, actor.Permissions, clientId, touched, cancellationToken);
        if (missing.IsFailure)
        {
            return missing.Error;
        }

        return missing.Value.Length == 0 ? UnitResult.Success<Error>() : AdminErrors.RoleAboveOwnRights(missing.Value);
    }

    private async Task<UnitResult<Error>> ApplyAsync(
        string clientId,
        IdentityUser user,
        string[] grant,
        string[] revoke,
        IReadOnlyList<string> modes,
        IReadOnlyList<string> defaults,
        CancellationToken cancellationToken)
    {
        UnitResult<Error> roles = await identityAdmin.SetClientRolesAsync(user.Id, clientId, grant, revoke, cancellationToken);
        if (roles.IsFailure)
        {
            return roles;
        }

        // Режим выбран, но больше недоступен (роль сняли) — роль по умолчанию, а без неё (в приложении нет ролей для всех) — первая роль.
        // Режима нет вовсе: если у приложения есть роль по умолчанию, не пишем — маппер токена и так берёт её, а пустой атрибут остаётся признаком «режим ещё не выбирали»
        // (по нему вход в /admin сам включает режим админа, 20.7; раньше запись «customer» при выдаче роли делала приглашённого админа «выбравшим customer», и
        // автовключение не срабатывало). Нет роли по умолчанию — режим некому подставить, пишем первую роль.
        string? mode = ActiveMode(clientId, user);
        string? fallback = defaults.Count > 0 ? defaults[0] : modes.Count > 0 ? modes[0] : null;
        bool unavailable = mode is null
            ? defaults.Count == 0 && fallback is not null
            : !string.Equals(mode, fallback, StringComparison.Ordinal) && !modes.Contains(mode, StringComparer.Ordinal);
        if (unavailable)
        {
            UnitResult<Error> reset = await identityAdmin.UpdateUserAsync(
                user.Id,
                new UserChanges(null, new Dictionary<string, string?>(StringComparer.Ordinal) { [ModeAttribute(clientId)] = fallback }),
                cancellationToken);
            if (reset.IsFailure)
            {
                return reset;
            }
        }

        // Сессии живы, но токены со старыми ролями сразу не принимаются: клиент обновит их без перелогина.
        return await accessChanges.UserChangedAsync(user.Id, cancellationToken);
    }

    // Режим в приложении сервиса — атрибут active_mode, в других приложениях — active_mode.{clientId}.
    private bool IsServiceApp(string clientId) => string.Equals(clientId, authentication.Value.Audience, StringComparison.Ordinal);

    private string ModeAttribute(string clientId) => IsServiceApp(clientId) ? AuthClaims.ACTIVE_MODE : UserAttributes.AppModeOf(clientId);

    private string? ActiveMode(string clientId, IdentityUser user) =>
        IsServiceApp(clientId) ? user.ActiveMode : user.AppModes?.GetValueOrDefault(clientId);
}
