using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace AuthService.Api.Configuration;

/// <summary>
/// 14.5: описание публичного API сервиса (OpenAPI 3, встроенный Microsoft.AspNetCore.OpenApi). Описание хранится в репозитории
/// (docs/api/openapi.json, вшито в сборку) и отдаётся по <c>/openapi/v1.json</c> как есть; из кода его генерирует тест
/// (OpenApiDocumentTests), а CI сравнивает с закоммиченным файлом (scripts/ci/check-openapi.sh). В описание входят только
/// пути интерфейса сервиса — /auth, /me, /security; служебные (health, метрики, демо, интерфейсы) не попадают. Секретов в нём нет:
/// только формы запросов и ответов. Все ответы с ошибкой — единый <c>ApiError</c> (docs/api-errors.md).
/// </summary>
public static class OpenApiConfiguration
{
    public const string DOCUMENT_NAME = "v1";
    public const string PATH = "/openapi/v1.json";
    public const string RESOURCE_NAME = "openapi.json";
    public const string SERVE_GENERATED_SETTING = "OpenApi:ServeGenerated";
    public const string GENERATED_PATH = "/openapi/generated/{documentName}.json";

    private static readonly string[] _publicPrefixes = ["/auth/", "/me/", "/security/"];

    public static IServiceCollection AddAuthServiceOpenApi(this IServiceCollection services)
    {
        services.AddOpenApi(DOCUMENT_NAME, options =>
        {
            // OpenAPI 3.0: его понимают все генераторы клиентов; 3.1 — не везде.
            options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_0;
            options.ShouldInclude = description => IsDescribed("/" + description.RelativePath);
            options.AddDocumentTransformer((document, _, _) =>
            {
                ApiDescriptions.DescribeDocument(document);
                return Task.CompletedTask;
            });
            options.AddOperationTransformer((operation, context, _) =>
            {
                ApiDescriptions.DescribeOperation(
                    operation,
                    context.Document,
                    context.Description.HttpMethod ?? string.Empty,
                    "/" + context.Description.RelativePath,
                    context.Description.ActionDescriptor.EndpointMetadata.OfType<IAuthorizeData>().ToArray());
                return Task.CompletedTask;
            });
        });

        return services;
    }

    /// <summary>Описание из репозитория: адрес без входа и без лимита (отдаётся из памяти, как страница сервиса).</summary>
    public static IEndpointRouteBuilder MapAuthServiceOpenApi(this WebApplication app)
    {
        // Для тестов и обновления файла: описание, собранное из кода «на лету». В обычной работе выключено (OpenApi:ServeGenerated),
        // сервис отдаёт только закоммиченный файл.
        if (app.Configuration.GetValue<bool>(SERVE_GENERATED_SETTING))
        {
            app.MapOpenApi(GENERATED_PATH).ExcludeFromDescription();
        }

        app.MapGet(PATH, () =>
        {
            Stream? stream = typeof(OpenApiConfiguration).Assembly.GetManifestResourceStream(RESOURCE_NAME);
            return stream is null
                ? Results.NotFound()
                : Results.File(stream, "application/json");
        }).ExcludeFromDescription();

        return app;
    }

    /// <summary>Входит ли путь в публичное описание: только /auth, /me и /security (демо, health, метрики и интерфейсы — нет).</summary>
    internal static bool IsDescribed(string path) =>
        string.Equals(path, "/me", StringComparison.OrdinalIgnoreCase)
        || Array.Exists(_publicPrefixes, prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
}
