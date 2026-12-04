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

namespace AuthService.Core.Features.Admin.UseCases.SecondFactorSettings;

/// <summary>
/// Второй фактор для ролей с правами управления — право sign-in.manage (админ проекта): GET/PUT /auth/admin/second-factor-settings —
/// включено ли требование. PUT — после недавнего входа, а включить — только тому, у кого есть свой второй фактор.
/// </summary>
public sealed class SecondFactorSettingsEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/auth/admin/second-factor-settings")
            .RequireUser()
            .RequirePermissions(AuthServicePermissions.SignIn.MANAGE);
        group.MapGet(string.Empty, GetAsync);
        group.MapPut(string.Empty, SetAsync);
    }

    private static async Task<EndpointResult<SecondFactorSettingsResponse>> GetAsync(
        [FromServices] SecondFactorSettingsHandler handler, CancellationToken cancellationToken)
    {
        Result<SecondFactorSettingsResponse, Error> result = await handler.GetAsync(cancellationToken);
        return result;
    }

    private static async Task<EndpointResult<SecondFactorSettingsResponse>> SetAsync(
        [FromBody] SetSecondFactorSettingsRequest request, [FromServices] CurrentUser caller, [FromServices] SecondFactorSettingsHandler handler,
        CancellationToken cancellationToken)
    {
        Result<SecondFactorSettingsResponse, Error> result =
            await handler.SetAsync(new SecondFactorActor(caller.Id, caller.AuthenticatedAt), request, cancellationToken);
        return result;
    }
}
