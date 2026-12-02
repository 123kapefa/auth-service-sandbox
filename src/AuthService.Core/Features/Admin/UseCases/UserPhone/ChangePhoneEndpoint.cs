using AuthService.Contracts.Admin;
using AuthService.Core.Authorization;
using AuthService.Core.Features.Admin.UseCases.AppUserRoles;
using CSharpFunctionalExtensions;
using Framework.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using PlatformAuth;
using SharedKernel;

namespace AuthService.Core.Features.Admin.UseCases.UserPhone;

/// <summary>
/// PUT /auth/admin/users/{userId}/phone { phone } — сменить номер телефона за человека (16.2). Право users.phone.change — уровень аккаунта, только админ
/// проекта; после недавнего входа; только покупатели (сотрудника — нет). Ответ — карточка и итог письма и завершения сессий.
/// </summary>
public sealed class ChangePhoneEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app) =>
        app.MapPut("/auth/admin/users/{userId:guid}/phone", Handle).RequirePermissions(AuthServicePermissions.Users.CHANGE_PHONE);

    private static async Task<EndpointResult<ChangePhoneResponse>> Handle(
        Guid userId,
        [FromBody] ChangePhoneRequest request,
        [FromServices] CurrentUser caller,
        [FromServices] ChangePhoneHandler handler,
        CancellationToken cancellationToken)
    {
        Result<ChangePhoneResponse, Error> result =
            await handler.HandleAsync(new RoleChangeActor(caller.Id, caller.AuthenticatedAt), userId, request, cancellationToken);
        return result;
    }
}
