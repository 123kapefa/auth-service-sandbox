using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;

namespace PlatformAuth.Errors;

/// <summary>
/// Единый формат ошибок конвейера (14.4): всё, что ASP.NET Core отдаёт без тела или с чужим — 404 неизвестного адреса, 405, 415, 400 при разборе запроса, фильтр хостов,
/// необработанное исключение (500), — приходит тем же JSON, что и ошибки сценариев. Подключается одним вызовом в начале конвейера сервиса.
/// </summary>
public static class PlatformErrorResponses
{
    /// <summary>
    /// Ответы без тела (4xx, 5xx) получают JSON с ошибкой, необработанные исключения — 500 <c>server.error</c> без подробностей (исключение целиком — в журнале, снаружи
    /// только идентификатор трассы). Не трогает ответы, у которых тело уже есть (ошибки сценариев, проверки здоровья), и редиректы.
    /// </summary>
    public static IApplicationBuilder UsePlatformErrorResponses(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.UseExceptionHandler(handler => handler.Run(WriteExceptionAsync));
        app.UseStatusCodePages(context => ApiError.WriteForStatusAsync(context.HttpContext, context.HttpContext.Response.StatusCode));
        return app;
    }

    private static Task WriteExceptionAsync(HttpContext context)
    {
        if (context.RequestAborted.IsCancellationRequested)
        {
            // Клиент ушёл — писать некому.
            return Task.CompletedTask;
        }

        // UseExceptionHandler очищает заголовки ответа: ошибка может нести токен из адреса (приглашение) — не даём её кэшировать.
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";

        // Подробностей исключения наружу не отдаём: само исключение уже записал в журнал ExceptionHandlerMiddleware.
        Exception? exception = context.Features.Get<IExceptionHandlerFeature>()?.Error;
        if (exception is BadHttpRequestException bad)
        {
            // Тело не разобрать, слишком большое, не тот тип: ошибка клиента, а не сбой сервиса.
            return ApiError.WriteForStatusAsync(context, bad.StatusCode is >= 400 and < 500 ? bad.StatusCode : StatusCodes.Status400BadRequest);
        }

        return ApiError.WriteForStatusAsync(context, StatusCodes.Status500InternalServerError);
    }
}
