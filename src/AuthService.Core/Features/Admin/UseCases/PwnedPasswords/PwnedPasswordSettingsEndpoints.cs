using AuthService.Contracts.Admin;
using AuthService.Core.Authorization;
using CSharpFunctionalExtensions;
using Framework.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using PlatformAuth;
using SharedKernel;

namespace AuthService.Core.Features.Admin.UseCases.PwnedPasswords;

/// <summary>Проверка паролей по базам утечек — право sign-in.manage (админ проекта): GET/PUT /auth/admin/pwned-password-settings.</summary>
public sealed class PwnedPasswordSettingsEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/auth/admin/pwned-password-settings")
            .RequireUser()
            .RequirePermissions(AuthServicePermissions.SignIn.MANAGE);
        group.MapGet(string.Empty, GetAsync);
        group.MapPut(string.Empty, SetAsync);
    }

    private static async Task<EndpointResult<PwnedPasswordSettingsResponse>> GetAsync(
        [FromServices] PwnedPasswordSettingsHandler handler, CancellationToken cancellationToken)
    {
        Result<PwnedPasswordSettingsResponse, Error> result = await handler.GetAsync(cancellationToken);
        return result;
    }

    private static async Task<EndpointResult<PwnedPasswordSettingsResponse>> SetAsync(
        [FromBody] SetPwnedPasswordSettingsRequest request, [FromServices] PwnedPasswordSettingsHandler handler, CancellationToken cancellationToken)
    {
        Result<PwnedPasswordSettingsResponse, Error> result = await handler.SetAsync(request, cancellationToken);
        return result;
    }
}
