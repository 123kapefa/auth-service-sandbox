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

namespace AuthService.Core.Features.Admin.UseCases.ProjectApps;

/// <summary>
/// Приложения проекта — право apps.manage (админ проекта, со свежим входом): GET /auth/admin/apps — список; POST /auth/admin/apps — создать;
/// PUT /auth/admin/apps/{code}/web — заменить адреса возврата.
/// </summary>
public sealed class ProjectAppsEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        RouteGroupBuilder apps = app.MapGroup("/auth/admin/apps")
            .RequireUser()
            .RequirePermissions(AuthServicePermissions.Apps.MANAGE);
        apps.MapGet(string.Empty, ListAsync);
        apps.MapPost(string.Empty, CreateAsync);
        apps.MapPut("{code}/web", SetWebAsync);
    }

    private static async Task<EndpointResult<IReadOnlyList<ProjectAppResponse>>> ListAsync(
        [FromServices] ProjectAppsHandler handler, CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<ProjectAppResponse>, Error> result = await handler.ListAsync(cancellationToken);
        return result;
    }

    private static async Task<EndpointResult<ProjectAppResponse>> CreateAsync(
        [FromBody] CreateProjectAppRequest request, [FromServices] ProjectAppsHandler handler, CancellationToken cancellationToken)
    {
        Result<ProjectAppResponse, Error> result = await handler.CreateAsync(request, cancellationToken);
        return result;
    }

    private static async Task<EndpointResult<ProjectAppResponse>> SetWebAsync(
        string code, [FromBody] SetProjectAppWebRequest request, [FromServices] ProjectAppsHandler handler, CancellationToken cancellationToken)
    {
        Result<ProjectAppResponse, Error> result = await handler.SetWebUrlsAsync(code, request, cancellationToken);
        return result;
    }
}
