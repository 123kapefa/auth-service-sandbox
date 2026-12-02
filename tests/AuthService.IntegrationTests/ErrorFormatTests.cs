using System.Net;
using System.Text;
using System.Text.Json;
using AuthService.Core.Authorization;
using AuthService.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PlatformAuth;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// 14.4: единый формат ошибок. Любая ошибка конвейера (401, 403, 404, 405, 415, 400 разбора, 429, 500) приходит тем же JSON-конвертом, что и ошибки
/// сценариев: result=null, isError=true, error.messages[].code, error.type, error.behavior, timeGenerated, traceId (= X-Trace-Id).
/// Не затронуты: проверки здоровья, метрики, страницы и статика.
/// </summary>
public sealed class ErrorFormatTests : IClassFixture<AuthServiceWebFactory>
{
    private const string SECRET = "secret-detail-xyz";
    private const string ROLES = "/auth/admin/apps/sandbox-api/roles";
    private static readonly Guid _orders = Guid.NewGuid();

    private readonly AuthServiceWebFactory _factory;

    public ErrorFormatTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        _factory.IdentityAdmin.Reset();
        _factory.IdentityAdmin.SeedAppRoles();
        _factory.Revocations.Reset();
    }

    [Fact]
    public async Task UnknownAddress_404_NotFoundEnvelope()
    {
        using HttpClient client = _factory.CreateClientFor(null);

        using HttpResponseMessage response = await client.GetAsync(new Uri("/no/such/route", UriKind.Relative));

        await AssertErrorAsync(response, HttpStatusCode.NotFound, "not_found", "NOT_FOUND");
    }

    [Fact]
    public async Task WrongMethod_405_Envelope()
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.Customer);

        using HttpResponseMessage response = await client.PostAsync(new Uri("/me/", UriKind.Relative), content: null);

        await AssertErrorAsync(response, HttpStatusCode.MethodNotAllowed, "request.method_not_allowed", "VALIDATION");
    }

    [Fact]
    public async Task WrongContentType_415_Envelope()
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.AdminInAdminMode);
        using var content = new StringContent("name=x", Encoding.UTF8, "text/plain");

        using HttpResponseMessage response = await client.PostAsync(new Uri(ROLES, UriKind.Relative), content);

        await AssertErrorAsync(response, HttpStatusCode.UnsupportedMediaType, "request.unsupported_media_type", "VALIDATION");
    }

    [Fact]
    public async Task BrokenJsonBody_400_Envelope()
    {
        // Не Development: там страница разработчика ASP.NET показывает подробности исключения вместо ответа сервиса.
        using WebApplicationFactory<Program> stand = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Docker");
            builder.UseSetting("ConnectionStrings:Redis", "localhost:1,abortConnect=false");
            builder.UseSetting("Keycloak:ClientSecret", "test-secret");
        });
        using HttpClient client = stand.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", _factory.CreateToken(TestUser.AdminInAdminMode));
        using var content = new StringContent("{ not json", Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await client.PostAsync(new Uri(ROLES, UriKind.Relative), content);

        await AssertErrorAsync(response, HttpStatusCode.BadRequest, "request.invalid", "VALIDATION");
    }

    [Fact]
    public async Task NoToken_401_UnauthorizedEnvelope_WithChallenge()
    {
        using HttpClient client = _factory.CreateClientFor(null);

        using HttpResponseMessage response = await client.GetAsync(new Uri("/me/", UriKind.Relative));

        await AssertErrorAsync(response, HttpStatusCode.Unauthorized, "auth.unauthorized", "AUTHENTICATION");
        Assert.Contains("Bearer", response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ForeignToken_401_TokenInvalidEnvelope()
    {
        using var foreign = new AuthServiceWebFactory();
        using HttpClient client = _factory.CreateClientWithToken(foreign.CreateToken(TestUser.Customer));

        using HttpResponseMessage response = await client.GetAsync(new Uri("/me/", UriKind.Relative));

        await AssertErrorAsync(response, HttpStatusCode.Unauthorized, "auth.token_invalid", "AUTHENTICATION");
        Assert.Contains("invalid_token", response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExpiredToken_401_TokenExpiredEnvelope()
    {
        string token = _factory.CreateToken(TestUser.Customer, issuedAt: DateTimeOffset.UtcNow.AddHours(-3));
        using HttpClient client = _factory.CreateClientWithToken(token);

        using HttpResponseMessage response = await client.GetAsync(new Uri("/me/", UriKind.Relative));

        await AssertErrorAsync(response, HttpStatusCode.Unauthorized, "auth.token_expired", "AUTHENTICATION");
    }

    [Fact]
    public async Task WrongMode_403_ModeRequiredEnvelope()
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.Customer);

        using HttpResponseMessage response = await client.GetAsync(new Uri(AccessProbeEndpoints.ADMIN_ONLY, UriKind.Relative));

        await AssertErrorAsync(response, HttpStatusCode.Forbidden, "auth.mode_required", "AUTHORIZATION");
    }

    [Fact]
    public async Task MissingPermission_403_PermissionMissingEnvelope()
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.Customer);

        using HttpResponseMessage response = await client.GetAsync(new Uri("/auth/admin/users", UriKind.Relative));

        await AssertErrorAsync(response, HttpStatusCode.Forbidden, "auth.permission_missing", "AUTHORIZATION");
    }

    [Fact]
    public async Task ServiceToken_WhereHumanIsNeeded_403_UserOnlyEnvelope()
    {
        using HttpClient client = _factory.CreateClientWithToken(_factory.CreateServiceToken("service-orders", _orders));

        using HttpResponseMessage response = await client.GetAsync(new Uri("/me/", UriKind.Relative));

        await AssertErrorAsync(response, HttpStatusCode.Forbidden, "auth.user_only", "AUTHORIZATION");
    }

    [Fact]
    public async Task Human_WhereServiceIsNeeded_403_ServiceOnlyEnvelope()
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.AdminInAdminMode);

        using HttpResponseMessage response = await client.GetAsync(new Uri($"/auth/services/users/{TestUser.Customer.Id}", UriKind.Relative));

        await AssertErrorAsync(response, HttpStatusCode.Forbidden, "auth.service_only", "AUTHORIZATION");
    }

    [Fact]
    public async Task ServiceWithoutPermission_403_PermissionMissingEnvelope()
    {
        using HttpClient client = _factory.CreateClientWithToken(_factory.CreateServiceToken("service-orders", _orders));

        using HttpResponseMessage response = await client.GetAsync(new Uri($"/auth/services/users/{TestUser.Customer.Id}", UriKind.Relative));

        await AssertErrorAsync(response, HttpStatusCode.Forbidden, "auth.permission_missing", "AUTHORIZATION");
    }

    [Fact]
    public async Task MissingCsrfHeader_403_Envelope()
    {
        using HttpClient client = _factory.CreateClientFor(null);
        client.DefaultRequestHeaders.Add("Cookie", $"{AuthCookies.ACCESS_TOKEN}={_factory.CreateToken(TestUser.Customer)}");

        using HttpResponseMessage response = await client.PostAsync(new Uri("/auth/logout", UriKind.Relative), content: null);

        await AssertErrorAsync(response, HttpStatusCode.Forbidden, "auth.csrf_header_required", "AUTHORIZATION");
    }

    [Fact]
    public async Task RateLimited_429_Envelope_Transient_WithRetryAfter()
    {
        using WebApplicationFactory<Program> limited = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:Enabled", "true");
            builder.UseSetting("RateLimiting:Login:PermitLimit", "1");
        });
        using HttpClient client = limited.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await client.GetAsync(new Uri("/auth/login?return_to=/me/", UriKind.Relative));

        using HttpResponseMessage response = await client.GetAsync(new Uri("/auth/login?return_to=/me/", UriKind.Relative));

        JsonElement body = await AssertErrorAsync(response, HttpStatusCode.TooManyRequests, "auth.rate_limited", "RATE_LIMIT", behavior: "Transient");
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.True(body.GetProperty("isError").GetBoolean());
    }

    [Fact]
    public async Task UnhandledException_500_NoDetails_FullInLog_SameTraceId()
    {
        using WebApplicationFactory<Program> broken = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Docker");
            builder.UseSetting("ConnectionStrings:Redis", "localhost:1,abortConnect=false");
            builder.UseSetting("Keycloak:ClientSecret", "test-secret");
            builder.ConfigureTestServices(services => services.AddSingleton<IStartupFilter, ThrowingFilter>());
        });
        using HttpClient client = broken.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/test/boom", UriKind.Relative));

        string raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(SECRET, raw, StringComparison.Ordinal);
        Assert.DoesNotContain("InvalidOperationException", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", raw, StringComparison.Ordinal);
        await AssertErrorAsync(response, HttpStatusCode.InternalServerError, "server.error", "FAILURE", rawBody: raw);
        Assert.Contains(_factory.Logs.Entries, entry => entry.Level >= LogLevel.Error && entry.Text.Contains(SECRET, StringComparison.Ordinal));
    }

    [Fact]
    public async Task PipelineError_HasTheSameShapeAsScenarioError()
    {
        // Ошибка сценария (Envelope из SharedKernel) и ошибка конвейера (ApiError пакета Platform.Authentication) — одни и те же поля.
        using HttpClient service = _factory.CreateClientWithToken(
            _factory.CreateServiceToken("service-orders", _orders, AuthServicePermissions.ServiceAccess.USERS_READ));
        using HttpResponseMessage scenario = await service.GetAsync(new Uri($"/auth/services/users/{Guid.NewGuid()}", UriKind.Relative));
        Assert.Equal(HttpStatusCode.NotFound, scenario.StatusCode);
        using HttpClient anonymous = _factory.CreateClientFor(null);
        using HttpResponseMessage pipeline = await anonymous.GetAsync(new Uri("/no/such/route", UriKind.Relative));

        using JsonDocument scenarioBody = JsonDocument.Parse(await scenario.Content.ReadAsStringAsync());
        using JsonDocument pipelineBody = JsonDocument.Parse(await pipeline.Content.ReadAsStringAsync());

        Assert.Equal(Names(scenarioBody.RootElement), Names(pipelineBody.RootElement));
        Assert.Equal(Names(scenarioBody.RootElement.GetProperty("error")), Names(pipelineBody.RootElement.GetProperty("error")));
        Assert.Equal(
            Names(scenarioBody.RootElement.GetProperty("error").GetProperty("messages")[0]),
            Names(pipelineBody.RootElement.GetProperty("error").GetProperty("messages")[0]));
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task HealthChecks_KeepTheirOwnAnswer(string path)
    {
        using HttpClient client = _factory.CreateClientFor(null);

        using HttpResponseMessage response = await client.GetAsync(new Uri(path, UriKind.Relative));

        string raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("isError", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Redirect_And_SuccessfulAnswer_AreNotTouched()
    {
        using HttpClient browser = _factory.CreateBrowserClient();
        using HttpResponseMessage redirect = await browser.GetAsync(new Uri("/auth/login?return_to=/me/", UriKind.Relative));
        Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
        Assert.Empty(await redirect.Content.ReadAsStringAsync());

        using HttpClient client = _factory.CreateClientFor(TestUser.Customer);
        using JsonDocument ok = JsonDocument.Parse(await client.GetStringAsync(new Uri("/me/", UriKind.Relative)));
        Assert.False(ok.RootElement.GetProperty("isError").GetBoolean());
    }

    private static string[] Names(JsonElement element) => [.. element.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)];

    // Каждый вид ошибки: статус, форма конверта (как у Envelope сценариев), тип, код, поведение, traceId = X-Trace-Id.
    private static async Task<JsonElement> AssertErrorAsync(
        HttpResponseMessage response, HttpStatusCode status, string code, string type, string behavior = "Permanent", string? rawBody = null)
    {
        Assert.Equal(status, response.StatusCode);
        string text = rawBody ?? await response.Content.ReadAsStringAsync();
        Assert.True(response.Content.Headers.ContentType?.MediaType == "application/json", $"{response.Content.Headers.ContentType}: {text}");
        using JsonDocument document = JsonDocument.Parse(text);
        JsonElement root = document.RootElement.Clone();

        Assert.Equal(JsonValueKind.Null, root.GetProperty("result").ValueKind);
        Assert.True(root.GetProperty("isError").GetBoolean());
        Assert.True(root.TryGetProperty("timeGenerated", out JsonElement time) && time.GetDateTime() > DateTime.UtcNow.AddMinutes(-5));
        JsonElement error = root.GetProperty("error");
        Assert.Equal(type, error.GetProperty("type").GetString());
        Assert.Equal(behavior, error.GetProperty("behavior").GetString());
        JsonElement message = Assert.Single(error.GetProperty("messages").EnumerateArray());
        Assert.Equal(code, message.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(message.GetProperty("message").GetString()));
        Assert.True(message.TryGetProperty("invalidField", out _));
        string header = Assert.Single(response.Headers.GetValues("X-Trace-Id"));
        Assert.Equal(header, root.GetProperty("traceId").GetString());
        return root;
    }

    // Падает на /test/boom — исключение с «секретом», который не должен попасть в ответ.
    private sealed class ThrowingFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                app.Use((context, nextMiddleware) =>
                    context.Request.Path == "/test/boom" ? throw new InvalidOperationException(SECRET) : nextMiddleware(context));
                next(app);
            };
    }
}
