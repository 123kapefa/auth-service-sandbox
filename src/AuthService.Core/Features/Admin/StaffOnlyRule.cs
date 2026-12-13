using AuthService.Core.Abstractions;
using AuthService.Core.Features.Admin.UseCases.SecondFactorSettings;
using AuthService.Core.Features.Installation;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace AuthService.Core.Features.Admin;

/// <summary>
/// «Права управления — только у рабочих аккаунтов» (19.5, ADR 0039). Проект со входом сотрудников (<c>Installation:StaffLogin</c>): роль, в составе которой есть право
/// управления (<see cref="AdminSecondFactorRequirement.PrivilegedPermissions"/>: роли и их выдача, учётные данные людей, способы входа, сервисы проекта), выдаётся
/// только аккаунту, привязанному ко входу сотрудников; обычному аккаунту проекта — отказ. Вторая половина — в токене: плагин Keycloak не кладёт права управления
/// аккаунту без привязки (<c>StaffOnlyRules</c>), поэтому и уже выданная роль до админки не достаёт. Приглашение (создаёт обычный аккаунт) на такую роль тоже отказано: для
/// коллег — приглашение коллеги (рабочий аккаунт).
/// </summary>
public sealed class StaffOnlyRule(IIdentityAdmin identityAdmin, IOptions<InstallationOptions> installation)
{
    /// <summary>Алиас провайдера входа сотрудников в проекте.</summary>
    public const string STAFF_PROVIDER = "staff";

    /// <summary>Правило действует: проект со входом сотрудников.</summary>
    public bool Enabled => installation.Value.StaffLogin;

    /// <summary>Среди прав есть право управления.</summary>
    public static bool IsManagement(IReadOnlySet<string> permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        return permissions.Overlaps(AdminSecondFactorRequirement.PrivilegedPermissions);
    }

    /// <summary>Выдать человеку роли с этими правами можно? Нет права управления или правило выключено — да; иначе — только если человек привязан ко входу сотрудников.</summary>
    public async Task<UnitResult<Error>> CheckGrantAsync(Guid userId, IReadOnlySet<string> grantedPermissions, CancellationToken cancellationToken)
    {
        if (!Enabled || !IsManagement(grantedPermissions))
        {
            return UnitResult.Success<Error>();
        }

        Result<IReadOnlyList<string>, Error> linked = await identityAdmin.GetLinkedProvidersAsync(userId, cancellationToken);
        if (linked.IsFailure)
        {
            return linked.Error; // сомневаемся — не выдаём
        }

        return linked.Value.Contains(STAFF_PROVIDER, StringComparer.Ordinal) ? UnitResult.Success<Error>() : AdminErrors.StaffOnlyRole();
    }

    /// <summary>Приглашение на роль с правами: создаёт обычный аккаунт проекта, поэтому на роль с правом управления отказ.</summary>
    public UnitResult<Error> CheckInvitation(IReadOnlySet<string> permissions) =>
        Enabled && IsManagement(permissions) ? AdminErrors.StaffOnlyRole() : UnitResult.Success<Error>();
}
