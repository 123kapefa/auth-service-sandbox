using AuthService.Contracts.Admin;
using AuthService.Core.Authorization;
using AuthService.Core.Features.Admin;
using CSharpFunctionalExtensions;
using Framework.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using PlatformAuth;
using SharedKernel;

namespace AuthService.Core.Features.Invitations;

/// <summary>
/// Приглашения сотрудников в приложение (14.7), право invitations.manage на приложение (админ проекта — по токену, админ приложения — по своим ролям в нём):
/// GET /auth/admin/apps/{clientId}/invitations — список со статусами; GET …/roles — роли, в которые можно пригласить; POST — пригласить (ссылка в ответе, показывается один раз);
/// POST …/{id}/resend — отправить заново (новая ссылка, прежняя не работает); POST …/{id}/revoke — отозвать.
/// </summary>
public sealed class InvitationsEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        RouteGroupBuilder invitations = app.MapGroup("/auth/admin/apps/{clientId}/invitations")
            .RequireAppPermission(AuthServicePermissions.StaffInvitations.MANAGE);
        invitations.MapGet(string.Empty, ListAsync);
        invitations.MapGet("/roles", RolesAsync);
        invitations.MapPost(string.Empty, CreateAsync);
        invitations.MapPost("/{id:guid}/resend", ResendAsync);
        invitations.MapPost("/{id:guid}/revoke", RevokeAsync);
    }

    private static async Task<EndpointResult<IReadOnlyList<InvitationResponse>>> ListAsync(
        string clientId, [FromServices] InvitationsHandler handler, CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<InvitationResponse>, Error> result = await handler.ListAsync(clientId, cancellationToken);
        return result;
    }

    private static async Task<EndpointResult<IReadOnlyList<AssignableRoleResponse>>> RolesAsync(
        string clientId, [FromServices] InvitationsHandler handler, CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<AssignableRoleResponse>, Error> result = await handler.RolesAsync(clientId, cancellationToken);
        return result;
    }

    private static async Task<EndpointResult<IssuedInvitationResponse>> CreateAsync(
        string clientId,
        [FromBody] CreateInvitationRequest request,
        HttpContext httpContext,
        [FromServices] CurrentUser caller,
        [FromServices] InvitationsHandler handler,
        CancellationToken cancellationToken)
    {
        Result<IssuedInvitation, Error> result = await handler.CreateAsync(caller, clientId, request, cancellationToken);
        return Issued(result, httpContext.Request);
    }

    private static async Task<EndpointResult<IssuedInvitationResponse>> ResendAsync(
        string clientId,
        Guid id,
        HttpContext httpContext,
        [FromServices] CurrentUser caller,
        [FromServices] InvitationsHandler handler,
        CancellationToken cancellationToken)
    {
        Result<IssuedInvitation, Error> result = await handler.ResendAsync(caller, clientId, id, cancellationToken);
        return Issued(result, httpContext.Request);
    }

    private static async Task<EndpointResult<InvitationResponse>> RevokeAsync(
        string clientId, Guid id, [FromServices] InvitationsHandler handler, CancellationToken cancellationToken)
    {
        Result<InvitationResponse, Error> result = await handler.RevokeAsync(clientId, id, cancellationToken);
        return result;
    }

    private static Result<IssuedInvitationResponse, Error> Issued(Result<IssuedInvitation, Error> result, HttpRequest request)
    {
        if (result.IsFailure)
        {
            return result.Error;
        }

        return new IssuedInvitationResponse(
            InvitationsHandler.ToResponse(result.Value.Invitation, result.Value.Invitation.CreatedAt),
            InviteUrl.For(request, result.Value.Token).ToString(),
            "manual");
    }
}
