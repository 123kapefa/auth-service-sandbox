using System.Net;
using System.Text.Json;
using AuthService.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// 14.5: описание публичного API (OpenAPI). Закоммиченный docs/api/openapi.json должен совпадать с тем, что сервис генерирует из своего кода;
/// сервис отдаёт его по /openapi/v1.json без входа. Расхождение — красный тест с подсказкой команды: scripts/api/update-openapi.sh.
/// Обновление файла — тот же тест с OPENAPI_UPDATE=1 (его запускает update-openapi.sh); scripts/ci/check-openapi.sh в CI берёт сгенерированное через OPENAPI_OUTPUT и показывает diff.
/// </summary>
public sealed class OpenApiDocumentTests(AuthServiceWebFactory factory) : IClassFixture<AuthServiceWebFactory>
{
    private const string UPDATE_VARIABLE = "OPENAPI_UPDATE";
    private const string OUTPUT_VARIABLE = "OPENAPI_OUTPUT";

    [Fact]
    public async Task Committed_description_matches_code()
    {
        string generated = await GenerateAsync();
        string path = CommittedPath();

        // Сравнение снаружи (scripts/ci/check-openapi.sh): сгенерированное — в указанный файл, diff с закоммиченным покажет скрипт.
        if (Environment.GetEnvironmentVariable(OUTPUT_VARIABLE) is { Length: > 0 } output)
        {
            await File.WriteAllTextAsync(output, generated);
            return;
        }

        if (Environment.GetEnvironmentVariable(UPDATE_VARIABLE) == "1")
        {
            await File.WriteAllTextAsync(path, generated);
            return;
        }

        string committed = Normalize(await File.ReadAllTextAsync(path));
        Assert.True(
            committed == generated,
            "Описание API (docs/api/openapi.json) разошлось с кодом сервиса. Обновите его командой scripts/api/update-openapi.sh и закоммитьте файл.");
    }

    [Fact]
    public async Task Served_without_login_and_equals_committed_file()
    {
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Normalize(await File.ReadAllTextAsync(CommittedPath())), Normalize(await response.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Contains_key_paths_with_russian_tags()
    {
        using JsonDocument document = await ServedAsync();
        JsonElement paths = document.RootElement.GetProperty("paths");

        foreach (string path in new[]
        {
            "/auth/login", "/auth/refresh", "/auth/logout", "/auth/admin/subscriptions", "/auth/admin/subscriptions/{id}/rotate-secret",
            "/auth/admin/apps/{clientId}/invitations", "/auth/invite/{token}", "/auth/services/users/{userId}", "/me", "/security/sessions",
        })
        {
            Assert.True(paths.TryGetProperty(path, out _), $"в описании нет пути {path}");
        }

        string tags = document.RootElement.GetProperty("tags").GetRawText();
        Assert.Contains("Подписки на события", tags, StringComparison.Ordinal);
        Assert.Contains("Приглашения", tags, StringComparison.Ordinal);
        Assert.Contains("Вход и сессия", tags, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Errors_use_the_single_ApiError_schema()
    {
        using JsonDocument document = await ServedAsync();
        JsonElement login = document.RootElement.GetProperty("paths").GetProperty("/auth/admin/subscriptions").GetProperty("post");

        string notFound = login.GetProperty("responses").GetProperty("404").GetRawText();
        Assert.Contains("#/components/schemas/ApiError", notFound, StringComparison.Ordinal);
        JsonElement schema = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("ApiError");
        Assert.True(schema.GetProperty("properties").TryGetProperty("error", out _));
        Assert.True(schema.GetProperty("properties").TryGetProperty("traceId", out _));
    }

    [Fact]
    public async Task Does_not_describe_internal_paths_or_expose_secrets()
    {
        string text = Normalize(await File.ReadAllTextAsync(CommittedPath()));
        using JsonDocument document = JsonDocument.Parse(text);

        foreach (JsonProperty path in document.RootElement.GetProperty("paths").EnumerateObject())
        {
            Assert.DoesNotContain("/health", path.Name, StringComparison.Ordinal);
            Assert.DoesNotContain("metrics", path.Name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("/test-access", path.Name, StringComparison.Ordinal);
            Assert.DoesNotContain("openapi", path.Name, StringComparison.Ordinal);
            Assert.True(
                path.Name.StartsWith("/auth/", StringComparison.Ordinal) || path.Name.StartsWith("/me", StringComparison.Ordinal)
                    || path.Name.StartsWith("/security/", StringComparison.Ordinal),
                $"неожиданный путь {path.Name}");
        }

        // Только схемы и имена: ни адреса стенда, ни значений ключей.
        Assert.DoesNotContain("localhost", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("BEGIN PRIVATE KEY", text, StringComparison.Ordinal);
    }

    private async Task<JsonDocument> ServedAsync()
    {
        using HttpClient client = factory.CreateClient();
        return JsonDocument.Parse(await client.GetStringAsync(new Uri("/openapi/v1.json", UriKind.Relative)));
    }

    private async Task<string> GenerateAsync()
    {
        // Отдельный экземпляр сервиса с включённой выдачей «живого» описания: в обычной работе её нет.
        using WebApplicationFactory<Program> generating = factory.WithWebHostBuilder(builder => builder.UseSetting("OpenApi:ServeGenerated", "true"));
        using HttpClient client = generating.CreateClient();
        return Normalize(await client.GetStringAsync(new Uri("/openapi/generated/v1.json", UriKind.Relative)));
    }

    // Одинаковые переводы строк и одна строка в конце: файл не зависит от ОС, на которой его сгенерировали.
    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n') + "\n";

    private static string CommittedPath()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AuthService.slnx")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory?.FullName ?? throw new InvalidOperationException("Не найден корень репозитория (AuthService.slnx)."), "docs", "api", "openapi.json");
    }
}
