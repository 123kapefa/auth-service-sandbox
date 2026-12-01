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

namespace AuthService.Core.Features.Admin.UseCases.Consent;

/// <summary>
/// Согласие на обработку персональных данных — право sign-in.manage (админ проекта): GET/PUT /auth/admin/consent-settings —
/// включено ли, версия документа, ссылка, текст.
/// </summary>
public sealed class ConsentSettingsEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        RouteGroupBuilder consent = app.MapGroup("/auth/admin/consent-settings")
            .RequireUser()
            .RequirePermissions(AuthServicePermissions.SignIn.MANAGE);
        consent.MapGet(string.Empty, GetAsync);
        consent.MapPut(string.Empty, SetAsync);
    }

    private static async Task<EndpointResult<ConsentSettingsResponse>> GetAsync(
        [FromServices] ConsentSettingsHandler handler, CancellationToken cancellationToken)
    {
        Result<ConsentSettingsResponse, Error> result = await handler.GetAsync(cancellationToken);
        return result;
    }

    private static async Task<EndpointResult<ConsentSettingsResponse>> SetAsync(
        [FromBody] SetConsentSettingsRequest request, [FromServices] ConsentSettingsHandler handler, CancellationToken cancellationToken)
    {
        Result<ConsentSettingsResponse, Error> result = await handler.SetAsync(request, cancellationToken);
        return result;
    }
}
