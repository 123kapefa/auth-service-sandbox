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

namespace AuthService.Core.Features.NewDeviceNotices;

/// <summary>
/// GET /me/notifications — свои настройки уведомлений; PUT /me/notifications { newDevice } — включить или выключить уведомление о входе с нового устройства
/// (выключить — только после недавнего входа). Любой вошедший — только своё.
/// </summary>
public sealed class NotificationSettingsEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/me/notifications").RequireUser();
        group.MapGet(string.Empty, GetAsync);
        group.MapPut(string.Empty, SetAsync);
    }

    private static async Task<EndpointResult<NotificationSettingsResponse>> GetAsync(
        [FromServices] CurrentUser user,
        [FromServices] NotificationSettingsHandler handler,
        CancellationToken cancellationToken) =>
        user.Id is { } id
            ? await handler.GetAsync(id, cancellationToken)
            : Result.Failure<NotificationSettingsResponse, Error>(AuthErrors.SessionMissing());

    private static async Task<EndpointResult<NotificationSettingsResponse>> SetAsync(
        [FromBody] SetNotificationSettingsRequest request,
        [FromServices] CurrentUser user,
        [FromServices] NotificationSettingsHandler handler,
        CancellationToken cancellationToken) =>
        user.Id is { } id
            ? await handler.SetAsync(new NotificationSettingsActor(id, user.AuthenticatedAt), request, cancellationToken)
            : Result.Failure<NotificationSettingsResponse, Error>(AuthErrors.SessionMissing());
}
