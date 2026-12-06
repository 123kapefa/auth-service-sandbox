using AuthService.Core.Abstractions;
using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.Core.Features.FirstSetup;

/// <summary>
/// Есть ли в проекте админ проекта: человек с ролью <see cref="ADMIN_ROLE"/>, выданной напрямую в приложении сервиса входа (так выдаёт и
/// <c>scripts/project/add-admin.py</c>, и первичная настройка). Роль, полученная только через группу или составную роль, здесь не видна:
/// такой админ настройку не закрывает — создайте первого админа скриптом.
/// </summary>
public static class ProjectAdmins
{
    /// <summary>Роль админа проекта в приложении сервиса входа.</summary>
    public const string ADMIN_ROLE = "admin";

    /// <summary>true — хотя бы один есть. Ошибка (в том числе NotFound: приложения или роли нет) передаётся как есть.</summary>
    public static async Task<Result<bool, Error>> AnyAsync(IIdentityAdmin identityAdmin, string clientId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identityAdmin);

        Result<IReadOnlyList<IdentityUser>, Error> admins = await identityAdmin.GetRoleUsersAsync(clientId, ADMIN_ROLE, 0, 1, cancellationToken);
        return admins.IsFailure ? admins.Error : admins.Value.Count > 0;
    }

    /// <summary>
    /// Есть ли в проекте хоть один человек (служебные учётки в этот список не попадают). «Свежий» проект после установки пуст; проект с людьми, но без админа с прямой ролью —
    /// обычно установка, где админы получают роль через группу или составную роль: такой проект первичная настройка не трогает.
    /// </summary>
    public static async Task<Result<bool, Error>> AnyPeopleAsync(IIdentityAdmin identityAdmin, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identityAdmin);

        Result<IReadOnlyList<IdentityUser>, Error> people = await identityAdmin.SearchUsersAsync(null, 0, 1, cancellationToken);
        return people.IsFailure ? people.Error : people.Value.Count > 0;
    }
}
