using AuthService.Contracts.Me;
using AuthService.Core.Features.Auth;
using CSharpFunctionalExtensions;
using Framework.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using PlatformAuth;
using SharedKernel;

namespace AuthService.Core.Features.AccountDeletion;

/// <summary>
/// Удаление аккаунта самим человеком (15.3): GET /me/account-deletion — состояние (none, pending, blocked); POST /me/account-deletion
/// { confirmed: true } — запросить удаление (после недавнего входа; единственному админу приложения — account_deletion.last_admin);
/// DELETE /me/account-deletion — отменить до срока. Любой вошедший — только своё.
/// </summary>
public sealed class AccountDeletionEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/me/account-deletion").RequireUser();
        group.MapGet(string.Empty, GetAsync);
        group.MapPost(string.Empty, RequestAsync);
        group.MapDelete(string.Empty, CancelAsync);
    }

    private static async Task<EndpointResult<AccountDeletionResponse>> GetAsync(
        [FromServices] CurrentUser user,
        [FromServices] AccountDeletionHandler handler,
        CancellationToken cancellationToken) =>
        user.Id is { } id
            ? await handler.GetAsync(id, cancellationToken)
            : Result.Failure<AccountDeletionResponse, Error>(AuthErrors.SessionMissing());

    private static async Task<EndpointResult<AccountDeletionResponse>> RequestAsync(
        [FromBody] RequestAccountDeletionRequest request,
        [FromServices] CurrentUser user,
        [FromServices] AccountDeletionHandler handler,
        CancellationToken cancellationToken) =>
        user.Id is { } id
            ? await handler.RequestAsync(new AccountDeletionActor(id, user.AuthenticatedAt), request, cancellationToken)
            : Result.Failure<AccountDeletionResponse, Error>(AuthErrors.SessionMissing());

    private static async Task<EndpointResult<AccountDeletionResponse>> CancelAsync(
        [FromServices] CurrentUser user,
        [FromServices] AccountDeletionHandler handler,
        CancellationToken cancellationToken) =>
        user.Id is { } id
            ? await handler.CancelAsync(id, cancellationToken)
            : Result.Failure<AccountDeletionResponse, Error>(AuthErrors.SessionMissing());
}
