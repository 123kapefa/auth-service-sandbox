using AuthService.Contracts.Auth;
using CSharpFunctionalExtensions;
using Framework.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Net.Http.Headers;
using SharedKernel;

namespace AuthService.Core.Features.FirstSetup;

/// <summary>
/// Первичная настройка (16.1.1, ADR 0035), без входа: GET /auth/first-setup — открыта ли настройка (200 или 404, без подробностей); POST /auth/first-setup
/// { code, email, phone?, password, protectOwner? } — создать первого админа проекта. Закрытая настройка отвечает 404 как несуществующая страница;
/// верный и неверный код различаются только ответом на отправку формы (403), и только пока настройка открыта. Ответы — без кэша. Лимит запросов — по IP
/// (<c>RateLimiting:FirstSetup</c>, 5 в час на отправку). Страница настройки — <c>/setup/</c> (wwwroot/setup).
/// </summary>
public sealed class FirstSetupEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/auth/first-setup", StateAsync);
        app.MapPost("/auth/first-setup", CreateAsync);
    }

    private static async Task<EndpointResult<FirstSetupStateResponse>> StateAsync(
        HttpContext httpContext,
        [FromServices] FirstSetupHandler handler,
        CancellationToken cancellationToken)
    {
        NoStore(httpContext);
        return await handler.IsOpenAsync(cancellationToken)
            ? Result.Success<FirstSetupStateResponse, Error>(new FirstSetupStateResponse(true, handler.IsStaff))
            : Result.Failure<FirstSetupStateResponse, Error>(FirstSetupErrors.Closed());
    }

    private static async Task<EndpointResult<FirstSetupResponse>> CreateAsync(
        [FromBody] FirstSetupRequest request,
        HttpContext httpContext,
        [FromServices] FirstSetupHandler handler,
        CancellationToken cancellationToken)
    {
        NoStore(httpContext);
        Result<FirstSetupResponse, Error> result = await handler.HandleAsync(request, cancellationToken);
        AuthMetrics.FirstSetupResult(Classify(result));
        return result;
    }

    /// <summary>Итог для метрики: только метка, без кода, почты и пароля.</summary>
    internal static string Classify(Result<FirstSetupResponse, Error> result)
    {
        if (result.IsSuccess)
        {
            return "created";
        }

        string code = result.Error.Messages.Count > 0 ? result.Error.Messages[0].Code : string.Empty;
        return code switch
        {
            "first_setup.closed" => "closed",
            "first_setup.code_rejected" => "code_rejected",
            "first_setup.contact_taken" => "contact_taken",
            "first_setup.password_rejected" => "password_rejected",
            _ when result.Error.Type == ErrorType.VALIDATION => "invalid",
            _ => "error",
        };
    }

    private static void NoStore(HttpContext httpContext)
    {
        httpContext.Response.Headers[HeaderNames.CacheControl] = "no-store";
        httpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
    }
}
