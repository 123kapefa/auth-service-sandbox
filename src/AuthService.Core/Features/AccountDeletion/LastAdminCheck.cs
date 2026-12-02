using AuthService.Core.Abstractions;
using AuthService.Core.Features.Admin;
using AuthService.Core.Features.Admin.UseCases.AppUserRoles;
using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.Core.Features.AccountDeletion;

/// <summary>
/// «Последний админ приложения» (15.3). Приложение — клиент Keycloak с ролями (<see cref="AppCatalog"/>). Админ приложения — тот, у кого среди действующих
/// ролей в нём (выданных напрямую и через составные) есть право управлять ролями: <c>users.roles.manage</c> или <c>roles.manage</c>
/// (<see cref="UserRolesHandler.PrivilegedPermissions"/>) — то же, что даёт роль admin и что требует недавнего входа при выдаче. Остальные права
/// (блокировка, журнал, приглашения) админом не делают. Человек — последний админ приложения, если среди других <b>включённых</b> пользователей
/// ни у кого нет роли с таким правом. Проверка идёт по всем приложениям, видимым сервису, в том числе по самому сервису входа (там админ проекта).
/// Любой сбой Keycloak — ошибка, а не «не последний»: сомневаемся — не удаляем.
/// </summary>
public sealed class LastAdminCheck(IIdentityAdmin identityAdmin)
{
    private const int PAGE_SIZE = 100;
    private const int MAX_PAGES = 50;

    /// <summary>Приложения, где человек последний админ (название или clientId); пусто — удалять можно.</summary>
    public async Task<Result<IReadOnlyList<string>, Error>> LastAdminOfAsync(Guid userId, CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<ClientInfo>, Error> clients = await identityAdmin.GetClientsAsync(cancellationToken);
        if (clients.IsFailure)
        {
            return clients.Error;
        }

        List<string> apps = [];
        foreach (ClientInfo client in clients.Value)
        {
            Result<bool, Error> last = await IsLastAdminAsync(userId, client.ClientId, cancellationToken);
            if (last.IsFailure)
            {
                return last.Error;
            }

            if (last.Value)
            {
                apps.Add(string.IsNullOrWhiteSpace(client.Name) ? client.ClientId : client.Name);
            }
        }

        return apps;
    }

    private async Task<Result<bool, Error>> IsLastAdminAsync(Guid userId, string clientId, CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<AppRole>, Error> catalog = await identityAdmin.GetAppRolesAsync(clientId, cancellationToken);
        if (catalog.IsFailure)
        {
            return catalog.Error.Type == ErrorType.NOT_FOUND ? Result.Success<bool, Error>(false) : catalog.Error;
        }

        if (!catalog.Value.Any(AppCatalog.IsRole))
        {
            return false; // клиент только для входа, не приложение
        }

        Result<IReadOnlyList<string>, Error> effective = await identityAdmin.GetEffectiveClientRolesAsync(userId, clientId, cancellationToken);
        if (effective.IsFailure)
        {
            return effective.Error.Type == ErrorType.NOT_FOUND ? Result.Success<bool, Error>(false) : effective.Error;
        }

        if (!HasPrivileged(effective.Value))
        {
            return false;
        }

        Result<IReadOnlyList<string>, Error> adminRoles = await AdminRolesAsync(clientId, catalog.Value, cancellationToken);
        if (adminRoles.IsFailure)
        {
            return adminRoles.Error;
        }

        foreach (string role in adminRoles.Value)
        {
            for (int page = 0; page < MAX_PAGES; page++)
            {
                Result<IReadOnlyList<IdentityUser>, Error> holders =
                    await identityAdmin.GetRoleUsersAsync(clientId, role, page * PAGE_SIZE, PAGE_SIZE, cancellationToken);
                if (holders.IsFailure)
                {
                    return holders.Error;
                }

                if (holders.Value.Any(holder => holder.Id != userId && holder.Enabled))
                {
                    return false; // есть другой админ
                }

                if (holders.Value.Count < PAGE_SIZE)
                {
                    break;
                }
            }
        }

        return true;
    }

    private static bool HasPrivileged(IEnumerable<string> names) =>
        names.Intersect(UserRolesHandler.PrivilegedPermissions, StringComparer.Ordinal).Any();

    // Роли приложения, дающие право управлять ролями: сами права (их можно выдать напрямую) и роли с таким правом в составе.
    private async Task<Result<IReadOnlyList<string>, Error>> AdminRolesAsync(string clientId, IReadOnlyList<AppRole> catalog, CancellationToken cancellationToken)
    {
        List<string> names = [.. catalog.Where(role => UserRolesHandler.PrivilegedPermissions.Contains(role.Name, StringComparer.Ordinal)).Select(role => role.Name)];
        foreach (AppRole role in catalog.Where(AppCatalog.IsRole))
        {
            Result<IReadOnlyList<string>, Error> composites = await identityAdmin.GetRoleCompositesAsync(clientId, role.Name, cancellationToken);
            if (composites.IsFailure)
            {
                return composites.Error;
            }

            if (HasPrivileged(composites.Value))
            {
                names.Add(role.Name);
            }
        }

        return names;
    }
}
