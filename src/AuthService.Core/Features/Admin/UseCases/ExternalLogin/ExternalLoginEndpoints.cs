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

namespace AuthService.Core.Features.Admin.UseCases.ExternalLogin;

/// <summary>
/// Внешний вход — право external-login.manage (админ проекта, со свежим входом): GET /auth/admin/external-login — провайдеры и их состояние;
/// PUT /auth/admin/external-login/{alias} — создать или изменить провайдера (Client ID, секрет, включить и выключить; Яндекс);
/// PUT /auth/admin/external-login/esia — Госуслуги (ЕСИА): мнемоника, сервис подписи, хэш сертификата, среда; POST /auth/admin/external-login/esia/check — проверка подключения.
/// </summary>
public sealed class ExternalLoginEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/auth/admin/external-login")
            .RequireUser()
            .RequirePermissions(AuthServicePermissions.ExternalLoginSettings.MANAGE);
        group.MapGet(string.Empty, ListAsync);
        group.MapPut("esia", SaveEsiaAsync);
        group.MapPost("esia/check", CheckEsiaAsync);
        group.MapPut("{alias}", SaveAsync);
    }

    private static async Task<EndpointResult<ExternalLoginProviderResponse>> SaveEsiaAsync(
        [FromBody] SaveEsiaRequest request, [FromServices] ExternalLoginHandler handler, CancellationToken cancellationToken)
    {
        Result<ExternalLoginProviderResponse, Error> result = await handler.SaveEsiaAsync(request, cancellationToken);
        return result;
    }

    private static async Task<EndpointResult<EsiaCheckResponse>> CheckEsiaAsync([FromServices] ExternalLoginHandler handler, CancellationToken cancellationToken)
    {
        Result<EsiaCheckResponse, Error> result = await handler.CheckEsiaAsync(cancellationToken);
        return result;
    }

    private static async Task<EndpointResult<IReadOnlyList<ExternalLoginProviderResponse>>> ListAsync(
        [FromServices] ExternalLoginHandler handler, CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<ExternalLoginProviderResponse>, Error> result = await handler.ListAsync(cancellationToken);
        return result;
    }

    private static async Task<EndpointResult<ExternalLoginProviderResponse>> SaveAsync(
        string alias, [FromBody] SaveExternalLoginRequest request, [FromServices] ExternalLoginHandler handler, CancellationToken cancellationToken)
    {
        Result<ExternalLoginProviderResponse, Error> result = await handler.SaveAsync(alias, request, cancellationToken);
        return result;
    }
}
