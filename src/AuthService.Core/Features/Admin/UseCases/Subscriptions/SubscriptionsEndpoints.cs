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

namespace AuthService.Core.Features.Admin.UseCases.Subscriptions;

/// <summary>
/// Подписки сервисов на события пользователя и доступа (14.2) — право services.manage (админ проекта), только человек, как и ключи сервисов:
/// GET /auth/admin/subscriptions — список, GET /auth/admin/subscriptions/event-types — на что можно подписаться, POST — создать (в ответе ключ подписи, один раз),
/// PUT /auth/admin/subscriptions/{id} — изменить, POST /auth/admin/subscriptions/{id}/rotate-secret — новый ключ, DELETE /auth/admin/subscriptions/{id}.
/// </summary>
public sealed class SubscriptionsEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        RouteGroupBuilder subscriptions = app.MapGroup("/auth/admin/subscriptions")
            .RequireUser()
            .RequirePermissions(AuthServicePermissions.ProjectServices.MANAGE);
        subscriptions.MapGet(string.Empty, ListAsync);
        subscriptions.MapGet("/event-types", EventTypesAsync);
        subscriptions.MapPost(string.Empty, CreateAsync);
        subscriptions.MapPut("/{id:guid}", UpdateAsync);
        subscriptions.MapPost("/{id:guid}/rotate-secret", RotateAsync);
        subscriptions.MapDelete("/{id:guid}", DeleteAsync);
    }

    private static async Task<EndpointResult<IReadOnlyList<SubscriptionResponse>>> ListAsync(
        [FromServices] SubscriptionsHandler handler, CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<SubscriptionResponse>, Error> result = Result.Success<IReadOnlyList<SubscriptionResponse>, Error>(await handler.ListAsync(cancellationToken));
        return result;
    }

    private static EndpointResult<IReadOnlyList<EventTypeResponse>> EventTypesAsync()
    {
        Result<IReadOnlyList<EventTypeResponse>, Error> result = Result.Success<IReadOnlyList<EventTypeResponse>, Error>(SubscriptionsHandler.EventTypesList());
        return result;
    }

    private static async Task<EndpointResult<IssuedSubscriptionResponse>> CreateAsync(
        [FromBody] CreateSubscriptionRequest request, [FromServices] SubscriptionsHandler handler, CancellationToken cancellationToken)
    {
        Result<IssuedSubscriptionResponse, Error> result = await handler.CreateAsync(request, cancellationToken);
        return result;
    }

    private static async Task<EndpointResult<SubscriptionResponse>> UpdateAsync(
        Guid id, [FromBody] UpdateSubscriptionRequest request, [FromServices] SubscriptionsHandler handler, CancellationToken cancellationToken)
    {
        Result<SubscriptionResponse, Error> result = await handler.UpdateAsync(id, request, cancellationToken);
        return result;
    }

    private static async Task<EndpointResult<IssuedSubscriptionResponse>> RotateAsync(
        Guid id, [FromServices] SubscriptionsHandler handler, CancellationToken cancellationToken)
    {
        Result<IssuedSubscriptionResponse, Error> result = await handler.RotateSecretAsync(id, cancellationToken);
        return result;
    }

    private static async Task<EndpointResult> DeleteAsync(
        Guid id, [FromServices] SubscriptionsHandler handler, CancellationToken cancellationToken)
    {
        UnitResult<Error> result = await handler.DeleteAsync(id, cancellationToken);
        return result;
    }
}
