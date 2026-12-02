using AuthService.Contracts.Admin;
using AuthService.Core.Authorization;
using CSharpFunctionalExtensions;
using Framework.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using PlatformAuth;
using SharedKernel;

namespace AuthService.Core.Features.Retention;

/// <summary>
/// Хранение данных (15.4) — право audit.view (то же, что у журнала; админ проекта): GET /auth/admin/retention — таблица политики сроков, только чтение.
/// </summary>
public sealed class RetentionEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app) =>
        app.MapGet("/auth/admin/retention", GetAsync).RequirePermissions(AuthServicePermissions.Audit.VIEW);

    private static async Task<EndpointResult<RetentionPolicyResponse>> GetAsync(
        [FromServices] RetentionPolicyHandler handler, CancellationToken cancellationToken)
    {
        Result<RetentionPolicyResponse, Error> result = await handler.GetAsync(cancellationToken);
        return result;
    }
}
