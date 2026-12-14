using AuthService.Contracts.Admin;
using AuthService.Core.Authorization;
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
    /// <summary>Права области админки: есть хотя бы одно — человек работает в админке проекта (profile.view и права приложений не в счёт).</summary>
    private static readonly HashSet<string> AdminArea = new(StringComparer.Ordinal)
    {
        AuthServicePermissions.Users.VIEW, AuthServicePermissions.Users.BLOCK, AuthServicePermissions.Users.MANAGE_ROLES, AuthServicePermissions.Users.MANAGE_SESSIONS,
        AuthServicePermissions.Users.MANAGE_CREDENTIALS, AuthServicePermissions.Users.CHANGE_PHONE, AuthServicePermissions.Audit.VIEW, AuthServicePermissions.ProjectServices.MANAGE,
        AuthServicePermissions.Branding.MANAGE, AuthServicePermissions.Apps.MANAGE, AuthServicePermissions.ExternalLoginSettings.MANAGE, AuthServicePermissions.StaffInvitations.MANAGE,
        AuthServicePermissions.SignIn.MANAGE, AuthServicePermissions.Roles.MANAGE,
    };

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

        // Вход сотрудников: список виден каждому рабочему аккаунту. В проекте со входом сотрудников — только тем, у кого есть права админки: названия и адреса внутренних проектов
        // не нужны покупателю с живой сессией (ревью 19.9). Нет прав — как будто адреса нет.
        if (!installation.Value.IsStaff && !caller.Permissions.Overlaps(AdminArea))
        {
            return Result.Failure<ProjectsResponse, Error>(Error.NotFound("projects.not_found", "Адрес не найден."));
        }

        return Result.Success<ProjectsResponse, Error>(
            new ProjectsResponse([.. installation.Value.Projects.Select(project => new ProjectResponse(project.Code, project.Name, project.Url))], installation.Value.IsStaff));
    }
}
