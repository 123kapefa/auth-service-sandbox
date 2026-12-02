using AuthService.Contracts.Admin;
using AuthService.Contracts.Me;
using SignInMethodsResponse = AuthService.Contracts.Me.SignInMethodsResponse;
using AuthService.Core.Abstractions;
using AuthService.Core.Authorization;
using AuthService.Core.Features.Admin.UseCases.AppUserRoles;
using AuthService.Core.Features.SignInMethods;
using CSharpFunctionalExtensions;
using Framework.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using PlatformAuth;
using SharedKernel;

namespace AuthService.Core.Features.Admin.UseCases.UserSignInMethods;

/// <summary>
/// GET /auth/admin/users/{userId}/sign-in-methods — способы входа пользователя (право users.view; менеджеру — только
/// покупатели); POST /auth/admin/users/{userId}/sign-in-methods/reset — вернуть способы по умолчанию (право
/// users.credentials.manage — уровень аккаунта, только админ проекта; после недавнего входа); DELETE
/// /auth/admin/users/{userId}/external-logins/{provider} — отвязать внешний вход (Яндекс ID, Госуслуги; 16.3) по тому же правилу «последний способ»,
/// что и в кабинете (право users.credentials.manage, после недавнего входа; письмо человеку, запись в журнал, все его сессии завершаются).
/// Выключать способы за человека админ не может.
/// </summary>
public sealed class UserSignInMethodsEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/auth/admin/users/{userId:guid}/sign-in-methods", GetAsync)
            .RequirePermissions(AuthServicePermissions.Users.VIEW);
        app.MapPost("/auth/admin/users/{userId:guid}/sign-in-methods/reset", ResetAsync)
            .RequirePermissions(AuthServicePermissions.Users.MANAGE_CREDENTIALS);
        app.MapDelete("/auth/admin/users/{userId:guid}/external-logins/{provider}", UnlinkAsync)
            .RequirePermissions(AuthServicePermissions.Users.MANAGE_CREDENTIALS);
    }

    private static async Task<EndpointResult<SignInMethodsResponse>> GetAsync(
        Guid userId,
        [FromServices] CurrentUser caller,
        [FromServices] AdminTargets targets,
        [FromServices] SignInMethodsHandler handler,
        CancellationToken cancellationToken)
    {
        Result<IdentityUser, Error> user = await targets.FindAsync(userId, AdminScope.OnlyCustomers(caller), cancellationToken);
        return user.IsFailure
            ? Result.Failure<SignInMethodsResponse, Error>(user.Error)
            : await handler.GetAsync(userId, cancellationToken);
    }

    private static async Task<EndpointResult<SignInMethodsResponse>> ResetAsync(
        Guid userId,
        [FromServices] CurrentUser caller,
        [FromServices] SignInMethodsHandler handler,
        CancellationToken cancellationToken)
    {
        Result<SignInMethodsResponse, Error> result =
            await handler.ResetAsync(new RoleChangeActor(caller.Id, caller.AuthenticatedAt), userId, cancellationToken);
        return result;
    }

    private static async Task<EndpointResult<UnlinkExternalLoginResponse>> UnlinkAsync(
        Guid userId,
        string provider,
        [FromServices] CurrentUser caller,
        [FromServices] SignInMethodsHandler handler,
        CancellationToken cancellationToken)
    {
        Result<UnlinkExternalLoginResponse, Error> result =
            await handler.UnlinkByAdminAsync(new RoleChangeActor(caller.Id, caller.AuthenticatedAt), userId, provider, cancellationToken);
        return result;
    }
}
