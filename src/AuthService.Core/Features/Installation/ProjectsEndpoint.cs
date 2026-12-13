using AuthService.Contracts.Admin;
using AuthService.Core.Features.Auth;
using CSharpFunctionalExtensions;
using Framework.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using PlatformAuth;
using SharedKernel;

namespace AuthService.Core.Features.Installation;

/// <summary>
/// GET /auth/projects — список проектов установки для переключателя в админке (19.3, ADR 0039). Только у экземпляра входа сотрудников
/// (<c>Installation:Role=Staff</c>) и у проекта со входом сотрудников (<c>Installation:StaffLogin</c>), в обычном проекте — 404, как несуществующий адрес. Любой вошедший рабочий аккаунт видит весь список: права
/// человека в проектах никто не сверяет, названия проектов внутри компании тайной не считаются.
/// </summary>
public sealed class ProjectsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app) =>
        app.MapGet("/auth/projects", Handle).RequireUser();

    private static EndpointResult<ProjectsResponse> Handle(
        [FromServices] IOptions<InstallationOptions> installation,
        [FromServices] CurrentUser caller)
    {
        if (!installation.Value.ShowsProjects)
        {
            return Result.Failure<ProjectsResponse, Error>(Error.NotFound("projects.not_found", "Адрес не найден."));
        }

        if (caller.Id is null)
        {
            return Result.Failure<ProjectsResponse, Error>(AuthErrors.SessionMissing());
        }

        return Result.Success<ProjectsResponse, Error>(
            new ProjectsResponse([.. installation.Value.Projects.Select(project => new ProjectResponse(project.Code, project.Name, project.Url))], installation.Value.IsStaff));
    }
}
