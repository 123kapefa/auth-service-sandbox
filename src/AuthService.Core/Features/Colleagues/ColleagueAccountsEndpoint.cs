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

namespace AuthService.Core.Features.Colleagues;

/// <summary>
/// POST /auth/services/colleague-accounts — завести рабочий аккаунт приглашаемого коллеги (19.6, ADR 0039). Только вход сотрудников и только по ключу проекта с правом
/// service.colleagues.invite — больше ключ ничего не умеет. В обычном проекте — 404.
/// </summary>
public sealed class ColleagueAccountsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app) =>
        app.MapPost("/auth/services/colleague-accounts", Handle).RequireService(AuthServicePermissions.ServiceAccess.COLLEAGUES_INVITE);

    private static async Task<EndpointResult<ColleagueAccountResponse>> Handle(
        [FromBody] ColleagueAccountRequest request,
        [FromServices] ColleagueAccountsHandler handler,
        CancellationToken cancellationToken) =>
        await handler.HandleAsync(request, cancellationToken);
}
