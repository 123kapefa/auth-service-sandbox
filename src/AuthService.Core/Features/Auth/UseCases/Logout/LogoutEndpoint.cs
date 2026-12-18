using AuthService.Contracts.Auth;
using AuthService.Core.Features.Auth.Cookies;
using AuthService.Core.Features.Auth.ReturnUrls;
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
/// <para>
/// <c>?return_to=/admin/</c> — куда вернуть браузер после выхода (относительный путь, проверенный как адрес возврата); без него — корень сервиса (кабинет). Админка
/// передаёт свой адрес (20.12, 8а): иначе после выхода админ оказывался на публичной странице входа проекта, а не во входе сотрудников, и упирался в «нужен второй фактор».
/// </para>
/// </summary>
public sealed class LogoutEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app) => app.MapPost("/auth/logout", Handle);

    private static async Task<EndpointResult<LogoutResponse>> Handle(
        HttpContext httpContext,
        [FromServices] LogoutHandler handler,
        [FromServices] AuthCookieWriter cookies,
        [FromServices] CurrentUser user,
        [FromServices] ReturnUrlValidator returnUrls,
        [FromQuery(Name = "return_to")] string? returnTo,
        CancellationToken cancellationToken)
    {
        Result<LogoutOutcome, Error> logout;
        try
        {
            logout = await handler.HandleAsync(
                cookies.ReadRefreshToken(httpContext.Request),
                user.SessionId,
                cookies.ReadIdToken(httpContext.Request),
                PostLogout(httpContext.Request, returnTo, returnUrls),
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

    // Только свой относительный путь: адрес после выхода должен подходить под post.logout.redirect.uris клиента (адреса этого сервиса).
    private static Uri PostLogout(HttpRequest request, string? returnTo, ReturnUrlValidator returnUrls)
    {
        Uri root = CallbackUrl.PostLogout(request);
        return returnTo is { Length: > 1 } path && path.StartsWith('/') && returnUrls.IsAllowed(path) ? new Uri(root, path) : root;
    }
}
