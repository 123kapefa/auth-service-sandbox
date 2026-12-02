using AuthService.Core.Abstractions;
using AuthService.Core.Features.Admin.UseCases.AppUserRoles;
using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.Core.Features.Admin.UseCases.SecondFactorSettings;

/// <summary>
/// «Второй фактор обязателен по роли» (17.1) для карточки пользователя: проект включил требование, а у человека в каком-либо приложении
/// проекта есть роль (прямая, составная, по умолчанию), дающая привилегированное право. Список прав — <see cref="UserRolesHandler.PrivilegedPermissions"/>,
/// тот же, что у плагина Keycloak (<c>AdminSecondFactorRules.PRIVILEGED_PERMISSIONS</c>; совпадение проверяет тест). Любой сбой — «не обязателен»:
/// карточка открывается и без этой пометки.
/// </summary>
public sealed class AdminSecondFactorRequirement(IProjectAdminSecondFactor secondFactor, IIdentityAdmin identityAdmin)
{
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
            if (effective.IsSuccess && effective.Value.Intersect(UserRolesHandler.PrivilegedPermissions, StringComparer.Ordinal).Any())
            {
                return true;
            }
        }

        return false;
    }
}
