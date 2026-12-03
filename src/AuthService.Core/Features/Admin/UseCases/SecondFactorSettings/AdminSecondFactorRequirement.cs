using AuthService.Core.Abstractions;
using AuthService.Core.Authorization;
using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.Core.Features.Admin.UseCases.SecondFactorSettings;

/// <summary>
/// «Второй фактор обязателен по роли» (17.1) для карточки пользователя: проект включил требование, а у человека в каком-либо приложении
/// проекта есть роль (прямая, составная, по умолчанию), дающая привилегированное право. Список прав — <see cref="PrivilegedPermissions"/>,
/// тот же, что у плагина Keycloak (<c>AdminSecondFactorRules.PRIVILEGED_PERMISSIONS</c>; совпадение проверяет тест). Это не список «свежего входа при выдаче ролей»
/// (<c>UserRolesHandler.PrivilegedPermissions</c>) — другая модель, шире. Любой сбой — «не обязателен»:
/// карточка открывается и без этой пометки.
/// </summary>
public sealed class AdminSecondFactorRequirement(IProjectAdminSecondFactor secondFactor, IIdentityAdmin identityAdmin)
{
    /// <summary>
    /// Права, при которых нужен второй фактор: управление ролями и выдачей ролей, учётными данными людей, способами входа проекта и сервисами проекта —
    /// всё, чем захваченная учётка отдаёт проект целиком.
    /// </summary>
    public static IReadOnlyList<string> PrivilegedPermissions { get; } =
    [
        AuthServicePermissions.Users.MANAGE_ROLES,
        AuthServicePermissions.Roles.MANAGE,
        AuthServicePermissions.Users.MANAGE_CREDENTIALS,
        AuthServicePermissions.SignIn.MANAGE,
        AuthServicePermissions.ProjectServices.MANAGE,
    ];

    public async Task<bool> IsRequiredAsync(Guid userId, CancellationToken cancellationToken)
    {
        Result<AdminSecondFactorSettings, Error> settings = await secondFactor.GetAsync(cancellationToken);
        if (settings.IsFailure || !settings.Value.Enabled)
        {
            return false;
        }

        Result<IReadOnlyList<ClientInfo>, Error> clients = await identityAdmin.GetClientsAsync(cancellationToken);
        if (clients.IsFailure)
        {
            return false;
        }

        foreach (ClientInfo client in clients.Value)
        {
            Result<IReadOnlyList<string>, Error> effective = await identityAdmin.GetEffectiveClientRolesAsync(userId, client.ClientId, cancellationToken);
            if (effective.IsSuccess && effective.Value.Intersect(PrivilegedPermissions, StringComparer.Ordinal).Any())
            {
                return true;
            }
        }

        return false;
    }
}
