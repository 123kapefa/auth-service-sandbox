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

namespace AuthService.Core.Features.Admin.UseCases.PhoneSettings;

/// <summary>Поле номера проекта — право sign-in.manage (админ проекта): GET/PUT /auth/admin/phone-settings — страна по умолчанию, страны проекта и таблица стран.</summary>
public sealed class PhoneSettingsEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/auth/admin/phone-settings")
            .RequireUser()
            .RequirePermissions(AuthServicePermissions.SignIn.MANAGE);
        group.MapGet(string.Empty, GetAsync);
        group.MapPut(string.Empty, SetAsync);
    }

    private static async Task<EndpointResult<PhoneSettingsResponse>> GetAsync(
        [FromServices] PhoneSettingsHandler handler, CancellationToken cancellationToken)
    {
        Result<PhoneSettingsResponse, Error> result = await handler.GetAsync(cancellationToken);
        return result;
    }

    private static async Task<EndpointResult<PhoneSettingsResponse>> SetAsync(
        [FromBody] SetPhoneSettingsRequest request, [FromServices] PhoneSettingsHandler handler, CancellationToken cancellationToken)
    {
        Result<PhoneSettingsResponse, Error> result = await handler.SetAsync(request, cancellationToken);
        return result;
    }
}
