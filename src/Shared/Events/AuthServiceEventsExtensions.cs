using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PlatformAuth.Errors;

namespace AuthService.Events;

/// <summary>Коды ошибок приёма событий (единый формат ошибок — <see cref="ApiError"/>).</summary>
public static class AuthServiceEventsErrorCodes
{
    public const string SIGNATURE_MISSING = "events.signature_missing";
    public const string SIGNATURE_INVALID = "events.signature_invalid";
    public const string TIMESTAMP_EXPIRED = "events.timestamp_expired";
    public const string BODY_INVALID = "events.body_invalid";
    public const string HANDLER_FAILED = "events.handler_failed";
}

public static class AuthServiceEventsExtensions
{
    /// <summary>
    /// Подключить приём событий: настройки — секция <c>AuthServiceEvents</c> (обязателен <c>SigningSecret</c>), обработчики — в <paramref name="configure"/>.
    /// </summary>
    public static IServiceCollection AddAuthServiceEvents(
        this IServiceCollection services, IConfiguration configuration, Action<AuthServiceEventsBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<AuthServiceEventsOptions>()
            .Bind(configuration.GetSection(AuthServiceEventsOptions.SECTION_NAME))
            .Validate(options => !string.IsNullOrWhiteSpace(options.SigningSecret), "Не задан ключ подписи AuthServiceEvents:SigningSecret")
            .Validate(options => options.Path.StartsWith('/'), "AuthServiceEvents:Path должен начинаться с «/»")
            .Validate(options => options.ToleranceSeconds > 0 && options.MaxBodyBytes > 0, "ToleranceSeconds и MaxBodyBytes должны быть больше нуля")
            .ValidateOnStart();

        AuthServiceEventsBuilder builder = new();
        configure?.Invoke(builder);
        services.AddSingleton(new AuthServiceEventHandlers(builder));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IEventDeduplicator, InMemoryEventDeduplicator>();
        return services;
    }

    /// <summary>
    /// Адрес приёма событий (<c>AuthServiceEvents:Path</c>, по умолчанию <c>/auth/events</c>). Вход здесь — подпись, а не токен: эндпоинт открыт для анонимных
    /// запросов и сам отклоняет всё, что подписано не тем ключом.
    /// </summary>
    public static RouteHandlerBuilder MapAuthServiceEvents(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        AuthServiceEventsOptions options = endpoints.ServiceProvider.GetRequiredService<IOptions<AuthServiceEventsOptions>>().Value;
        Func<HttpContext, Task<IResult>> handler = ReceiveAsync; // не RequestDelegate: результат IResult должен быть записан в ответ
        return endpoints.MapPost(options.Path, handler).AllowAnonymous().WithName("AuthServiceEvents");
    }

    private static async Task<IResult> ReceiveAsync(HttpContext context)
    {
        IServiceProvider services = context.RequestServices;
        AuthServiceEventsOptions options = services.GetRequiredService<IOptions<AuthServiceEventsOptions>>().Value;
        ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("AuthService.Events");
        CancellationToken cancellationToken = context.RequestAborted;

        string? body = await ReadBodyAsync(context.Request, options.MaxBodyBytes, cancellationToken);
        if (body is null)
        {
            return new ErrorResult(StatusCodes.Status413PayloadTooLarge, ApiErrorCodes.PAYLOAD_TOO_LARGE, "Тело события слишком большое.");
        }

        SignatureResult signature = WebhookSignature.Verify(
            [options.SigningSecret, options.PreviousSigningSecret ?? string.Empty],
            context.Request.Headers["X-Auth-Timestamp"].ToString(),
            context.Request.Headers["X-Auth-Signature"].ToString(),
            body,
            services.GetRequiredService<TimeProvider>().GetUtcNow(),
            TimeSpan.FromSeconds(options.ToleranceSeconds));
        IResult? rejected = signature switch
        {
            SignatureResult.Missing => new ErrorResult(
                StatusCodes.Status401Unauthorized, AuthServiceEventsErrorCodes.SIGNATURE_MISSING, "Нет заголовков X-Auth-Signature и X-Auth-Timestamp."),
            SignatureResult.Invalid => new ErrorResult(
                StatusCodes.Status401Unauthorized, AuthServiceEventsErrorCodes.SIGNATURE_INVALID, "Подпись события не подходит."),
            SignatureResult.Expired => new ErrorResult(
                StatusCodes.Status401Unauthorized, AuthServiceEventsErrorCodes.TIMESTAMP_EXPIRED, "Время события вне допустимого окна: запрос устарел или часы расходятся."),
            _ => null,
        };
        if (rejected is not null)
        {
            return rejected;
        }

        AuthServiceEvent? authEvent = Parse(body, context.Request.Headers["X-Auth-Delivery-Attempt"].ToString());
        if (authEvent is null)
        {
            return new ErrorResult(StatusCodes.Status400BadRequest, AuthServiceEventsErrorCodes.BODY_INVALID, "Тело события не разобрать: нужны id, type, userId, occurredAt.");
        }

        AuthServiceEventHandlers handlers = services.GetRequiredService<AuthServiceEventHandlers>();
        if (!handlers.IsHandled(authEvent.Type))
        {
            // Неизвестный или неинтересный тип — не ошибка: иначе сервис будет повторять доставку того, что получатель принимать не собирается.
            return Results.NoContent();
        }

        IEventDeduplicator deduplicator = services.GetRequiredService<IEventDeduplicator>();
        if (!await deduplicator.TryBeginAsync(authEvent.Id, cancellationToken))
        {
            return Results.NoContent(); // повтор: уже обработано (или обрабатывается), сервису достаточно 2xx
        }

        try
        {
            await handlers.DispatchAsync(services, authEvent, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            await deduplicator.ReleaseAsync(authEvent.Id, CancellationToken.None);
            throw;
        }
#pragma warning disable CA1031 // обработчик — чужой код: любой его сбой должен привести к повтору доставки
        catch (Exception exception)
#pragma warning restore CA1031
        {
            await deduplicator.ReleaseAsync(authEvent.Id, CancellationToken.None);
            LogHandlerFailed(logger, authEvent.Type, authEvent.Id, exception);
            return new ErrorResult(
                StatusCodes.Status500InternalServerError, AuthServiceEventsErrorCodes.HANDLER_FAILED, "Событие не обработано, повторите доставку.", transient: true);
        }

        await deduplicator.CompleteAsync(authEvent.Id, CancellationToken.None);
        return Results.NoContent();
    }

    private static readonly Action<ILogger, string, string, Exception?> LogHandlerFailed = LoggerMessage.Define<string, string>(
        LogLevel.Error, new EventId(1, nameof(LogHandlerFailed)), "Событие {Type} ({Id}) не обработано, сервис повторит доставку");

    private static async Task<string?> ReadBodyAsync(HttpRequest request, int maxBytes, CancellationToken cancellationToken)
    {
        if (request.ContentLength > maxBytes)
        {
            return null;
        }

        using MemoryStream buffer = new();
        byte[] chunk = new byte[4096];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                return null;
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static AuthServiceEvent? Parse(string body, string attemptHeader)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("id", out JsonElement id) || id.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(id.GetString())
                || !root.TryGetProperty("type", out JsonElement type) || type.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(type.GetString())
                || !root.TryGetProperty("userId", out JsonElement userId) || !userId.TryGetGuid(out Guid user)
                || !root.TryGetProperty("occurredAt", out JsonElement occurredAt) || !occurredAt.TryGetDateTimeOffset(out DateTimeOffset occurred))
            {
                return null;
            }

            string? app = root.TryGetProperty("app", out JsonElement appElement) && appElement.ValueKind == JsonValueKind.String ? appElement.GetString() : null;
            JsonElement data = root.TryGetProperty("data", out JsonElement dataElement) ? dataElement.Clone() : default;
            int attempt = int.TryParse(attemptHeader, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ? parsed : 1;
            return new AuthServiceEvent(id.GetString()!, type.GetString()!, occurred, user, app, data, attempt);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Ответ в едином формате ошибок (14.4).
    private sealed class ErrorResult(int status, string code, string message, bool transient = false) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => ApiError.WriteAsync(httpContext, status, code, message, transient: transient);
    }
}
