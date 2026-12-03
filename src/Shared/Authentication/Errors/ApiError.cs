using Microsoft.AspNetCore.Http;
using PlatformAuth.Telemetry;

namespace PlatformAuth.Errors;

/// <summary>
/// Коды ошибок, которые отдаёт не сценарий сервиса, а сам конвейер (аутентификация, авторизация, защита, лимиты, маршрутизация, необработанные ошибки): единые
/// для всех сервисов проекта, подключивших пакет. Коды сценариев (users.not_found, roles.exists…) — в самом сервисе; полный перечень — docs/api-errors.md.
/// </summary>
public static class ApiErrorCodes
{
    public const string UNAUTHORIZED = "auth.unauthorized";
    public const string TOKEN_INVALID = "auth.token_invalid";
    public const string TOKEN_EXPIRED = "auth.token_expired";
    public const string ACCESS_CHANGED = "auth.access_changed";
    public const string REVOCATION_UNAVAILABLE = "auth.revocation_unavailable";
    public const string FORBIDDEN = "auth.forbidden";
    public const string PERMISSION_MISSING = "auth.permission_missing";
    public const string MODE_REQUIRED = "auth.mode_required";

    /// <summary>401: действие требует свежего подтверждения (step-up, ADR 0031) — в теле error.details: level, maxAgeSeconds.</summary>
    public const string STEP_UP_REQUIRED = "auth.step_up_required";
    public const string USER_ONLY = "auth.user_only";
    public const string SERVICE_ONLY = "auth.service_only";
    public const string CSRF_HEADER_REQUIRED = "auth.csrf_header_required";
    public const string RATE_LIMITED = "auth.rate_limited";
    public const string NOT_FOUND = "not_found";
    public const string BAD_REQUEST = "request.invalid";
    public const string METHOD_NOT_ALLOWED = "request.method_not_allowed";
    public const string UNSUPPORTED_MEDIA_TYPE = "request.unsupported_media_type";
    public const string PAYLOAD_TOO_LARGE = "request.too_large";
    public const string TIMEOUT = "request.timeout";
    public const string SERVER_ERROR = "server.error";
    public const string UNAVAILABLE = "service.unavailable";
    public const string HTTP_ERROR = "http.error";
}

/// <summary>
/// Единый ответ с ошибкой: тот же JSON, что у ответов сценариев (<c>Envelope</c> пакета Platform.SharedKernel) —
/// <c>{ result: null, error: { messages: [{ code, message, invalidField }], type, behavior }, isError: true, timeGenerated, traceId }</c>.
/// Пакет не зависит от SharedKernel, поэтому форма повторена здесь; совпадение проверяет тест (ErrorFormatTests).
/// </summary>
public static class ApiError
{
    /// <summary>Тип ошибки (как <c>ErrorType</c>) по статусу ответа.</summary>
    public static string TypeOf(int statusCode) => statusCode switch
    {
        StatusCodes.Status401Unauthorized => "AUTHENTICATION",
        StatusCodes.Status403Forbidden => "AUTHORIZATION",
        StatusCodes.Status404NotFound => "NOT_FOUND",
        StatusCodes.Status409Conflict => "CONFLICT",
        StatusCodes.Status429TooManyRequests => "RATE_LIMIT",
        >= 500 => "FAILURE",
        _ => "VALIDATION",
    };

    /// <summary>Записать ошибку: статус, JSON и идентификатор трассы (тот же, что в заголовке X-Trace-Id). Повтор того же запроса: <paramref name="transient"/> — может помочь.</summary>
    public static Task WriteAsync(
        HttpContext context,
        int statusCode,
        string code,
        string message,
        string? type = null,
        bool transient = false,
        string? invalidField = null,
        IReadOnlyDictionary<string, object?>? details = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Response.StatusCode = statusCode;
        Dictionary<string, object?> error = new(StringComparer.Ordinal)
        {
            ["messages"] = new[] { new { code, message, invalidField } },
            ["type"] = type ?? TypeOf(statusCode),
            ["behavior"] = transient ? "Transient" : "Permanent",
        };
        if (details is not null)
        {
            error["details"] = details; // только у ошибок, которым нужны данные для клиента (auth.step_up_required)
        }

        return context.Response.WriteAsJsonAsync(
            new
            {
                result = (object?)null,
                error,
                isError = true,
                timeGenerated = DateTime.UtcNow,
                traceId = TraceContext.CurrentId(context),
            },
            context.RequestAborted);
    }

    /// <summary>Ошибка по одному статусу, когда ответ пуст (404 маршрута, 405, 415, 400 от привязки и т. п.).</summary>
    public static Task WriteForStatusAsync(HttpContext context, int statusCode)
    {
        (string code, string message, bool transient) = statusCode switch
        {
            StatusCodes.Status400BadRequest => (ApiErrorCodes.BAD_REQUEST, "Запрос не удалось разобрать: проверьте адрес, параметры и тело.", false),
            StatusCodes.Status401Unauthorized => (ApiErrorCodes.UNAUTHORIZED, "Нужен вход: токен не передан или не принят.", false),
            StatusCodes.Status403Forbidden => (ApiErrorCodes.FORBIDDEN, "Недостаточно прав для этого действия.", false),
            StatusCodes.Status404NotFound => (ApiErrorCodes.NOT_FOUND, "Такого адреса или объекта нет.", false),
            StatusCodes.Status405MethodNotAllowed => (ApiErrorCodes.METHOD_NOT_ALLOWED, "Для этого адреса такой метод запроса не поддерживается.", false),
            StatusCodes.Status408RequestTimeout => (ApiErrorCodes.TIMEOUT, "Запрос не получен вовремя.", true),
            StatusCodes.Status413PayloadTooLarge => (ApiErrorCodes.PAYLOAD_TOO_LARGE, "Тело запроса слишком большое.", false),
            StatusCodes.Status415UnsupportedMediaType => (ApiErrorCodes.UNSUPPORTED_MEDIA_TYPE, "Тип содержимого не поддерживается: ждём application/json.", false),
            StatusCodes.Status429TooManyRequests => (ApiErrorCodes.RATE_LIMITED, "Слишком много запросов. Повторите позже.", true),
            StatusCodes.Status503ServiceUnavailable => (ApiErrorCodes.UNAVAILABLE, "Сервис временно недоступен. Повторите запрос позже.", true),
            >= 500 => (ApiErrorCodes.SERVER_ERROR, "Внутренняя ошибка сервера. Назовите в поддержке идентификатор трассы из ответа.", false),
            _ => (ApiErrorCodes.HTTP_ERROR, "Запрос не выполнен.", false),
        };
        return WriteAsync(context, statusCode, code, message, transient: transient);
    }
}
