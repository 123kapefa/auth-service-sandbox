using AuthService.Contracts.Auth;
using AuthService.Core.Abstractions;
using AuthService.Core.Authorization;
using AuthService.Core.Features.Admin;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using PlatformAuth;
using SharedKernel;

namespace AuthService.Core.Features.Auth.UseCases.SwitchMode;

/// <summary>
/// Вход в админку (<c>/admin</c>) включает режим админа сам (20.7). После входа действует режим по умолчанию (роль <c>customer</c> из ролей по умолчанию проекта),
/// и человек с ролью <c>admin</c> видел «Нет доступа к админке в режиме customer» до нажатия «Режим admin».
/// <para>
/// Срабатывает, только если вернуться нужно в <c>/admin</c> и режим ещё ни разу не выбирали (атрибута <c>active_mode</c> нет): сознательный выбор человека не перебивается.
/// Режим — роль человека с самыми широкими правами админки среди ролей, которые вообще пускают в админку (<see cref="Choose"/>): новые роли подхватываются сами и не получают больше, чем даёт роль; таких ролей нет — ничего не меняется (человек увидит «Нет доступа»). Меняется режим только в приложении сервиса входа
/// (<c>active_mode</c>): токены других приложений проекта читают свой <c>active_mode.{приложение}</c> и не затрагиваются. Это удобство, а не часть входа:
/// любой сбой оставляет токены как есть.
/// </para>
/// </summary>
public sealed partial class AdminModeOnLogin(
    IIdentityAdmin identityAdmin,
    UserAppRoles userRoles,
    SwitchModeHandler switchMode,
    IOptions<JwtAuthenticationOptions> authentication,
    ILogger<AdminModeOnLogin> logger)
{
    private const string ADMIN_PATH = "/admin";

    /// <summary>Права, с которых админка вообще открывается (как accessOf.any во фронтенде): роль без них в админку не пускает.</summary>
    private static readonly HashSet<string> _entry = new(StringComparer.Ordinal)
    {
        AuthServicePermissions.Users.VIEW,
        AuthServicePermissions.Audit.VIEW,
        AuthServicePermissions.ProjectServices.MANAGE,
        AuthServicePermissions.Branding.MANAGE,
        AuthServicePermissions.SignIn.MANAGE,
        AuthServicePermissions.Apps.MANAGE,
        AuthServicePermissions.ExternalLoginSettings.MANAGE,
        AuthServicePermissions.StaffInvitations.MANAGE,
        AuthServicePermissions.Roles.MANAGE,
    };

    /// <summary>Все права админки: по их числу сравнивается ширина роли.</summary>
    private static readonly HashSet<string> _panel = new(_entry, StringComparer.Ordinal)
    {
        AuthServicePermissions.Users.BLOCK,
        AuthServicePermissions.Users.MANAGE_ROLES,
        AuthServicePermissions.Users.MANAGE_SESSIONS,
        AuthServicePermissions.Users.MANAGE_CREDENTIALS,
        AuthServicePermissions.Users.CHANGE_PHONE,
    };

    /// <summary>Токены для cookie: с включённым режимом админа или исходные.</summary>
    public async Task<TokenSet> ApplyAsync(TokenSet tokens, string? returnTo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        if (!IsAdminReturn(returnTo))
        {
            return tokens;
        }

        try
        {
            if (Subject(tokens.AccessToken) is not { } id)
            {
                return tokens;
            }

            Result<IdentityUser, Error> user = await identityAdmin.GetUserAsync(id, cancellationToken);
            if (user.IsFailure || !user.Value.Enabled || user.Value.ActiveMode is not null)
            {
                return tokens;
            }

            Result<UserRoles, Error> roles = await userRoles.LoadAsync(id, authentication.Value.Audience, cancellationToken);
            if (roles.IsFailure || roles.Value.HasAccess == false || await PickAsync(roles.Value.Modes, cancellationToken) is not { } mode)
            {
                return tokens;
            }

            Result<ModeSwitched, Error> switched = await switchMode.Handle(id, new SwitchModeRequest(mode), tokens.RefreshToken, cancellationToken);
            return switched.IsSuccess && switched.Value.Tokens is { } refreshed ? refreshed : tokens;
        }
#pragma warning disable CA1031 // удобство входа не должно его ломать: любой сбой (Keycloak недоступен) — токены остаются прежними
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogNotSwitched(logger, exception);
            return tokens;
        }
    }

    private async Task<string?> PickAsync(IReadOnlyList<string> modes, CancellationToken cancellationToken)
    {
        List<(string Role, IReadOnlyCollection<string> Permissions)> candidates = [];
        foreach (string mode in modes)
        {
            Result<IReadOnlyList<string>, Error> composites =
                await identityAdmin.GetRoleCompositesAsync(authentication.Value.Audience, mode, cancellationToken);
            if (composites.IsSuccess)
            {
                candidates.Add((mode, composites.Value));
            }
        }

        return Choose(candidates);
    }

    /// <summary>
    /// Роль для админки: среди ролей, чьи права открывают админку (<c>users.view</c>, <c>audit.view</c>…), та, у которой прав админки больше всего; при равенстве — первая
    /// по порядку ролей. Роль не обязана называться <c>admin</c> или <c>manager</c>: новая роль с частью прав включится со своей частью, а админ не потеряет права
    /// из-за узкой роли рядом (порядок ролей для выбора не годится — свои роли стоят после <c>admin</c>). Подходящих нет — null.
    /// </summary>
    public static string? Choose(IReadOnlyList<(string Role, IReadOnlyCollection<string> Permissions)> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        string? best = null;
        int bestScore = 0;
        foreach ((string role, IReadOnlyCollection<string> permissions) in candidates)
        {
            if (!permissions.Any(_entry.Contains))
            {
                continue;
            }

            int score = permissions.Count(_panel.Contains);
            if (score > bestScore)
            {
                best = role;
                bestScore = score;
            }
        }

        return best;
    }

    /// <summary>
    /// Возврат ведёт в админку: относительный путь <c>/admin</c> или <c>/admin/…</c> (запрос и якорь не учитываются). Абсолютные адреса и пути с «..» не считаются:
    /// админка — это своё приложение сервиса входа. В <paramref name="returnTo"/> должен быть уже проверенный адрес возврата.
    /// </summary>
    public static bool IsAdminReturn(string? returnTo)
    {
        if (string.IsNullOrWhiteSpace(returnTo) || !returnTo.StartsWith('/'))
        {
            return false;
        }

        int end = returnTo.IndexOfAny(['?', '#']);
        string path = end < 0 ? returnTo : returnTo[..end];
        if (path.Contains("..", StringComparison.Ordinal) || path.Contains('\\', StringComparison.Ordinal))
        {
            return false;
        }

        return string.Equals(path, ADMIN_PATH, StringComparison.Ordinal) || path.StartsWith(ADMIN_PATH + "/", StringComparison.Ordinal);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin mode was not enabled at sign-in; tokens stay as issued")]
    private static partial void LogNotSwitched(ILogger logger, Exception exception);
}
