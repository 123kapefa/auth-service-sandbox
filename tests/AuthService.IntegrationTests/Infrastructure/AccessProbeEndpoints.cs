using AuthService.Core.Authorization;
using Framework.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PlatformAuth;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>
/// Тестовые маршруты (в боевом сервисе их нет) для политик «роль + режим» и права profile.view: у сервиса нет боевых
/// эндпоинтов, которые держатся только на них, а контракт библиотеки PlatformAuth проверять нужно.
/// </summary>
public sealed class AccessProbeEndpoints : IEndpoint
{
    public const string ADMIN_ONLY = "/test-access/admin-only/";
    public const string MANAGER_OR_ADMIN = "/test-access/manager-or-admin/";
    public const string PROFILE = "/test-access/profile/";

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet(ADMIN_ONLY, () => Results.Ok()).RequireAuthorization(AuthPolicies.ADMIN_ONLY);
        app.MapGet(MANAGER_OR_ADMIN, () => Results.Ok()).RequireAuthorization(AuthPolicies.MANAGER_OR_ADMIN);
        app.MapGet(PROFILE, () => Results.Ok()).RequirePermissions(AuthServicePermissions.Profiles.VIEW);
    }
}
