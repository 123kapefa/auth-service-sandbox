using AuthService.Core.Features.FirstSetup;

namespace AuthService.Api.Configuration;

/// <summary>
/// Интерфейсы сервиса входа (frontend/, React): админка доступа на /admin и личный кабинет на /account. Сборки лежат в
/// wwwroot/admin и wwwroot/account (в образе их собирает Dockerfile). Адреса разделов (/admin/users, /account/security…)
/// — маршруты самих приложений: на них отдаётся их index.html. CSP строгая: скрипты и стили — только свои файлы, API —
/// тот же origin. Исключение — тег &lt;style&gt;, который вставляют уведомления (sonner): разрешён по хэшу содержимого
/// (версия sonner закреплена в frontend/package.json; обновили — новый хэш подскажет консоль браузера, а оформление и
/// так придёт из собранного CSS).
/// </summary>
public static class FrontendExtensions
{
    public const string ADMIN_PATH = "/admin";
    public const string ACCOUNT_PATH = "/account";

    /// <summary>Страница первичной настройки (ADR 0035): HTML — из ресурса сборки и только пока настройка открыта; css и js — wwwroot/setup.</summary>
    public const string SETUP_PATH = "/setup";

    private static readonly string[] _paths = [ADMIN_PATH, ACCOUNT_PATH, SETUP_PATH];

    private static readonly Lazy<byte[]> _setupPage = new(() =>
    {
        using Stream stream = typeof(FrontendExtensions).Assembly.GetManifestResourceStream("setup-page.html")
            ?? throw new InvalidOperationException("Нет ресурса setup-page.html.");
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        return copy.ToArray();
    });

    // sonner 2.0.8: стили уведомлений и пустой тег до их вставки.
    private const string SONNER_STYLES =
        "'sha256-StEaX+se6YS7pqjzrzMIA0KaX9zF/8zAhvQXZAe5epY=' 'sha256-47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU='";

    private const string CONTENT_SECURITY_POLICY =
        "default-src 'self'; script-src 'self'; style-src 'self' " + SONNER_STYLES + "; img-src 'self' data:; connect-src 'self'; " +
        "object-src 'none'; base-uri 'self'; frame-ancestors 'none'; form-action 'self'";

    /// <summary>Заголовки безопасности для страниц и файлов интерфейсов — до раздачи файлов.</summary>
    public static WebApplication UseFrontendSecurityHeaders(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            if (Array.Exists(_paths, path => context.Request.Path.StartsWithSegments(path, StringComparison.OrdinalIgnoreCase)))
            {
                context.Response.Headers.ContentSecurityPolicy = CONTENT_SECURITY_POLICY;
                context.Response.Headers.XContentTypeOptions = "nosniff";
                context.Response.Headers["Referrer-Policy"] = "same-origin";
            }

            await next(context);
        });
        return app;
    }

    /// <summary>
    /// Маршруты интерфейсов без файла — их index.html (если интерфейс собран). Корень сервиса — личный кабинет: туда
    /// попадает пользователь, открывший адрес сервиса или вышедший; демо-страница для разработчика — на /dev/.
    /// </summary>
    public static WebApplication MapFrontends(this WebApplication app)
    {
        // Запрос переходит вместе с адресом: при возврате на корень (ReturnUrls:Default = «/») итог приглашения (invitation_error, invitation) и action_status
        // иначе терялись бы, и кабинет не мог бы их показать (20.3).
        app.MapGet("/", (HttpRequest request) => Results.Redirect($"{ACCOUNT_PATH}/{request.QueryString}"));
        app.MapGet(SETUP_PATH, SetupPageAsync); // и /setup, и /setup/: маршрут слэш на конце не различает
        app.MapFallbackToFile($"{ADMIN_PATH}/{{*path:nonfile}}", "admin/index.html");
        app.MapFallbackToFile($"{ACCOUNT_PATH}/{{*path:nonfile}}", "account/index.html");
        return app;
    }

    /// <summary>Страница первичной настройки: пока настройка открыта; закрыта — 404, как несуществующая страница (без подсказки, что она была).</summary>
    private static async Task<IResult> SetupPageAsync(HttpContext httpContext, FirstSetupHandler handler, CancellationToken cancellationToken)
    {
        if (!await handler.IsOpenAsync(cancellationToken))
        {
            return Results.NotFound();
        }

        httpContext.Response.Headers.CacheControl = "no-store";
        return Results.Bytes(_setupPage.Value, "text/html; charset=utf-8");
    }
}
