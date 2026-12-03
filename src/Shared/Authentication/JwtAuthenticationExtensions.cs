using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Net.Http.Headers;
using PlatformAuth.Csrf;
using PlatformAuth.Errors;
using PlatformAuth.Revocation;

namespace PlatformAuth;

public static class JwtAuthenticationExtensions
{
    /// <summary>Код ошибки 401, когда доступ изменился: клиенту — обновить токен (POST /auth/refresh) и повторить запрос.</summary>
    public const string ACCESS_CHANGED = "access_changed";

    private const string ACCESS_CHANGED_ITEM = "PlatformAuth.AccessChanged";

    /// <summary>Код ответа 503: хранилище отзывов недоступно, а режим при сбое — «закрыто».</summary>
    public const string REVOCATION_UNAVAILABLE = "revocation_unavailable";

    private const string REVOCATION_UNAVAILABLE_ITEM = "PlatformAuth.RevocationUnavailable";

    /// <summary>
    /// Проверка access-токенов сервера входа (Keycloak): подпись по ключам из discovery (RS256),
    /// iss, aud, срок действия. Настройки — секция Authentication, проверяются при старте.
    /// </summary>
    public static IServiceCollection AddPlatformJwtAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<JwtAuthenticationOptions>()
            .Bind(configuration.GetSection(JwtAuthenticationOptions.SECTION_NAME))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<JwtAuthenticationOptions>, JwtAuthenticationOptionsValidator>();

        // Срок «свежего» входа для действий с подтверждением (step-up): StepUp:RecentMinutes, по умолчанию 5.
        services.AddOptions<StepUpOptions>()
            .Bind(configuration.GetSection(StepUpOptions.SECTION_NAME))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<StepUpOptions>, StepUpOptionsValidator>());

        // Меняющие запросы с cookie токена требуют заголовок X-Requested-With (защита от CSRF); подключается сама, без вызова в сервисе.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStartupFilter, CsrfHeaderStartupFilter>());

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtAuthenticationOptions>>((bearer, settings) => Configure(bearer, settings.Value));

        return services;
    }

    private static void Configure(JwtBearerOptions bearer, JwtAuthenticationOptions settings)
    {
        bearer.Authority = settings.Authority;
        if (settings.ResolveMetadataAddress() is { } metadata)
        {
            bearer.MetadataAddress = metadata;
        }

        bearer.RequireHttpsMetadata = settings.RequireHttpsMetadata;

        // Claims остаются как в токене (role, sub), без переименования в длинные URI .NET.
        bearer.MapInboundClaims = false;

        bearer.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = settings.ResolveIssuer(),
            ValidateAudience = true,
            ValidAudience = settings.Audience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ClockSkew = TimeSpan.Zero,
            NameClaimType = AuthClaims.SUBJECT,
            RoleClaimType = AuthClaims.ROLE,
        };

        bearer.Events = new JwtBearerEvents
        {
            OnMessageReceived = context => ReadTokenFromCookie(context, settings),
            OnTokenValidated = RejectRevokedAsync,
            OnChallenge = ExplainChallengeAsync,
            OnForbidden = ExplainForbiddenAsync,
        };
    }

    // Мгновенный отзыв: подпись и срок токена в порядке, но его отозвали (блокировка, завершённая сессия, закрытый
    // доступ к приложению) или доступ изменился (роли, состав роли). Проверка есть, только если сервис подключил
    // хранилище отзывов (AddPlatformTokenRevocation).
    private static async Task RejectRevokedAsync(TokenValidatedContext context)
    {
        ITokenRevocationChecker? checker = context.HttpContext.RequestServices.GetService<ITokenRevocationChecker>();
        if (checker is null || context.Principal is null)
        {
            return;
        }

        switch (await checker.CheckAsync(context.Principal, context.HttpContext.RequestAborted))
        {
            case TokenStatus.Revoked:
                context.Fail("The token has been revoked.");
                break;
            case TokenStatus.AccessChanged:
                context.HttpContext.Items[ACCESS_CHANGED_ITEM] = true;
                context.Fail("Access has changed: refresh the token.");
                break;
            case TokenStatus.Unavailable:
                context.HttpContext.Items[REVOCATION_UNAVAILABLE_ITEM] = true;
                context.Fail("The token revocation store is unavailable.");
                break;
            case TokenStatus.Valid:
            default:
                break;
        }
    }

    // Любой 401 — в едином формате ошибок (14.4). Доступ изменился: error_description=access_changed в WWW-Authenticate и код
    // auth.access_changed в теле, клиент обновляет токен без перелогина и повторяет запрос. Хранилище отзывов недоступно — 503.
    private static async Task ExplainChallengeAsync(JwtBearerChallengeContext context)
    {
        context.HandleResponse();
        HttpContext http = context.HttpContext;
        if (http.Items.ContainsKey(REVOCATION_UNAVAILABLE_ITEM))
        {
            http.Response.Headers[HeaderNames.RetryAfter] = "5";
            await ApiError.WriteAsync(
                http,
                StatusCodes.Status503ServiceUnavailable,
                ApiErrorCodes.REVOCATION_UNAVAILABLE,
                "Не удаётся проверить токен: хранилище отзывов недоступно. Повторите запрос позже.",
                type: "FAILURE",
                transient: true);
            return;
        }

        if (http.Items.ContainsKey(ACCESS_CHANGED_ITEM))
        {
            http.Response.Headers[HeaderNames.WWWAuthenticate] = $"Bearer error=\"invalid_token\", error_description=\"{ACCESS_CHANGED}\"";
            await ApiError.WriteAsync(
                http,
                StatusCodes.Status401Unauthorized,
                ApiErrorCodes.ACCESS_CHANGED,
                "Доступ изменился: обновите токен (POST /auth/refresh) и повторите запрос.");
            return;
        }

        if (context.AuthenticateFailure is null)
        {
            http.Response.Headers[HeaderNames.WWWAuthenticate] = "Bearer";
            await ApiError.WriteAsync(http, StatusCodes.Status401Unauthorized, ApiErrorCodes.UNAUTHORIZED, "Нужен вход: токен не передан.");
            return;
        }

        if (context.AuthenticateFailure is SecurityTokenExpiredException)
        {
            http.Response.Headers[HeaderNames.WWWAuthenticate] = "Bearer error=\"invalid_token\", error_description=\"The token expired\"";
            await ApiError.WriteAsync(http, StatusCodes.Status401Unauthorized, ApiErrorCodes.TOKEN_EXPIRED, "Токен просрочен: обновите его (POST /auth/refresh) или войдите заново.");
            return;
        }

        http.Response.Headers[HeaderNames.WWWAuthenticate] = "Bearer error=\"invalid_token\"";
        await ApiError.WriteAsync(http, StatusCodes.Status401Unauthorized, ApiErrorCodes.TOKEN_INVALID, "Токен не принят: он недействителен или отозван. Войдите заново.");
    }

    // 403 в едином формате: причину (нет права, не тот режим, не тот вид доступа) кладёт PlatformAuthorizationResultHandler.
    private static Task ExplainForbiddenAsync(ForbiddenContext context)
    {
        (string code, string message) = PlatformAuthorizationResultHandler.ReasonOf(context.HttpContext);
        return ApiError.WriteAsync(context.HttpContext, StatusCodes.Status403Forbidden, code, message);
    }

    // Заголовок Authorization главнее: явно переданный токен (например, от другого сервиса)
    // не подменяется cookie, оставшейся в браузере.
    private static Task ReadTokenFromCookie(MessageReceivedContext context, JwtAuthenticationOptions settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.AccessTokenCookie)
            && !context.Request.Headers.ContainsKey(HeaderNames.Authorization)
            && context.Request.Cookies.TryGetValue(settings.AccessTokenCookie, out string? token)
            && !string.IsNullOrWhiteSpace(token))
        {
            context.Token = token;
        }

        return Task.CompletedTask;
    }
}
