using AuthService.Core.Features.Auth;
using AuthService.Core.Features.Auth.Cookies;
using AuthService.Core.Features.Auth.UseCases.Login;
using AuthService.Domain.Invitations;
using CSharpFunctionalExtensions;
using Framework.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Net.Http.Headers;
using SharedKernel;
using IResult = Microsoft.AspNetCore.Http.IResult;

namespace AuthService.Core.Features.Invitations;

/// <summary>
/// GET /auth/invite/{token} — ссылка приглашения. Проверяет токен, статус и срок и уводит человека на обычный вход Keycloak (PKCE) в оформлении приложения;
/// как приглашение запомнено — в зашифрованной cookie входа, <b>не в адресе</b>: дальше токена нигде нет (ни в адресе перехода на вход, ни в возврате).
/// Ответ — без кэша и с <c>Referrer-Policy: no-referrer</c>: адрес со ссылкой не уходит заголовком Referer на страницу входа. Лимит запросов — отдельная политика «invite».
/// Роли выдаются в /auth/callback после входа — <see cref="InvitationAcceptance.AcceptAsync"/>.
/// </summary>
public sealed class InviteEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app) => app.MapGet(InviteUrl.PREFIX + "/{token}", Handle);

    private static async Task<IResult> Handle(
        string token,
        HttpContext httpContext,
        [FromServices] InvitationAcceptance acceptance,
        [FromServices] LoginHandler login,
        [FromServices] LoginStateStore loginState,
        CancellationToken cancellationToken)
    {
        httpContext.Response.Headers[HeaderNames.CacheControl] = "no-store";
        httpContext.Response.Headers["Referrer-Policy"] = "no-referrer";

        Result<Invitation, Error> opened = await acceptance.OpenAsync(token, cancellationToken);
        if (opened.IsFailure)
        {
            return new EndpointResult<Invitation>(opened);
        }

        Result<LoginStart, Error> start = await login.Handle(
            null, false, null, null, opened.Value.ClientId, CallbackUrl.For(httpContext.Request), cancellationToken, viaStaff: true);
        if (start.IsFailure)
        {
            return new EndpointResult<LoginStart>(start);
        }

        AuthMetrics.LoginStarted();
        loginState.Save(httpContext.Response, start.Value.State with { InvitationId = opened.Value.Id });
        return Results.Redirect(start.Value.RedirectTo.ToString());
    }
}
