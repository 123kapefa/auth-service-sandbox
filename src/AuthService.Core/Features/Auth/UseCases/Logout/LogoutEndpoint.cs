using AuthService.Contracts.Auth;
using AuthService.Core.Features.Auth.Cookies;
using CSharpFunctionalExtensions;
using Framework.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using SharedKernel;
using PlatformAuth;

namespace AuthService.Core.Features.Auth.UseCases.Logout;

/// <summary>
/// POST /auth/logout — завершить сессию в Keycloak и удалить cookie (cookie удаляются в любом случае). Вход в админку через вход сотрудников (19.4): в ответе
/// <c>redirectTo</c> — адрес выхода на сервере входа, на который страница уводит браузер (завершается и вход сотрудников).
/// </summary>
public sealed class LogoutEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app) => app.MapPost("/auth/logout", Handle);

    private static async Task<EndpointResult<LogoutResponse>> Handle(
        HttpContext httpContext,
        [FromServices] LogoutHandler handler,
        [FromServices] AuthCookieWriter cookies,
        [FromServices] CurrentUser user,
        CancellationToken cancellationToken)
    {
        Result<LogoutOutcome, Error> logout;
        try
        {
            logout = await handler.HandleAsync(
                cookies.ReadRefreshToken(httpContext.Request),
                user.SessionId,
                cookies.ReadIdToken(httpContext.Request),
                CallbackUrl.PostLogout(httpContext.Request),
                cancellationToken);
        }
        catch (Exception)
        {
            AuthMetrics.LoggedOut(success: false); // например, Redis недоступен: отметку отзыва не записали
            throw;
        }

        AuthMetrics.LoggedOut(logout.IsSuccess);
        cookies.Clear(httpContext.Response);
        return logout.IsFailure
            ? Result.Failure<LogoutResponse, Error>(logout.Error)
            : Result.Success<LogoutResponse, Error>(new LogoutResponse(logout.Value.RedirectTo?.ToString()));
    }
}
