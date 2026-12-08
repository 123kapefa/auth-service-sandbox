using System.Net;
using System.Text;
using System.Text.Json;
using AuthService.Core.Abstractions;
using AuthService.Infrastructure.Keycloak;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PlatformAuth;
using Xunit;

namespace AuthService.UnitTests;

// Плагин Keycloak platform-apps подменён HTTP-заглушкой: какие запросы уходят и как разбираются ответы.
public sealed class KeycloakProjectAppsTests : IDisposable
{
    private const string REALM = "http://keycloak:8180/realms/shop";
    private const string APPS = $"{REALM}/platform-apps/apps";

    private readonly FakePlugin _keycloak = new();

    [Fact]
    public async Task List_ByServiceAccountToken_Parsed()
    {
        _keycloak.Body = """[{ "code": "orders", "name": "Заказы", "webUrls": ["https://orders.example.com"], "defaultRole": "employee" }, { "code": "crm", "name": "CRM", "webUrls": [], "defaultRole": null }]""";

        IReadOnlyList<ProjectApp> apps = (await Create().ListAsync(default)).Value;

        Assert.Equal(["orders", "crm"], apps.Select(app => app.Code));
        Assert.Equal(["https://orders.example.com"], apps[0].WebUrls);
        Assert.Null(apps[1].DefaultRole);
        FakePlugin.Call get = _keycloak.Calls[1];
        Assert.Equal(("GET", APPS, "service-account-token"), (get.Method, get.Url, get.Bearer));
    }

    [Fact]
    public async Task Create_SendsAllFields()
    {
        _keycloak.Body = """{ "code": "orders", "name": "Заказы", "webUrls": ["https://orders.example.com"], "defaultRole": "employee" }""";

        ProjectApp app = (await Create().CreateAsync(new NewProjectApp("orders", "Заказы", "employee", ["https://orders.example.com"]), default)).Value;

        Assert.Equal("orders", app.Code);
        FakePlugin.Call post = _keycloak.Calls[1];
        Assert.Equal(("POST", APPS, "service-account-token"), (post.Method, post.Url, post.Bearer));
        using JsonDocument body = JsonDocument.Parse(post.Body);
        Assert.Equal("orders", body.RootElement.GetProperty("code").GetString());
        Assert.Equal("Заказы", body.RootElement.GetProperty("name").GetString());
        Assert.Equal("employee", body.RootElement.GetProperty("defaultRole").GetString());
        Assert.Equal("https://orders.example.com", body.RootElement.GetProperty("webUrls")[0].GetString());
    }

    [Fact]
    public async Task SetWebUrls_PutToApp_CodeEscaped()
    {
        _keycloak.Body = """{ "code": "orders", "name": "Заказы", "webUrls": [], "defaultRole": null }""";

        await Create().SetWebUrlsAsync("orders", [], default);

        FakePlugin.Call put = _keycloak.Calls[1];
        Assert.Equal(("PUT", $"{APPS}/orders/web"), (put.Method, put.Url));
        using JsonDocument body = JsonDocument.Parse(put.Body);
        Assert.Equal(0, body.RootElement.GetProperty("webUrls").GetArrayLength());
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "", "projectApps.not_permitted")]
    [InlineData(HttpStatusCode.Unauthorized, "", "projectApps.not_permitted")]
    [InlineData(HttpStatusCode.NotFound, "", "projectApps.not_installed")]
    [InlineData(HttpStatusCode.NotFound, """{ "error": "not_found" }""", "apps.not_found")]
    [InlineData(HttpStatusCode.Conflict, """{ "error": "exists", "field": "code" }""", "projectApps.exists")]
    [InlineData(HttpStatusCode.BadRequest, """{ "error": "invalid", "field": "code", "message": "Код зарезервирован." }""", "projectApps.invalid")]
    [InlineData(HttpStatusCode.InternalServerError, """{ "error": "not_configured", "message": "нет разрешения" }""", "projectApps.not_configured")]
    [InlineData(HttpStatusCode.InternalServerError, "", "auth.provider.unavailable")]
    [InlineData(HttpStatusCode.BadGateway, "<html>proxy</html>", "auth.provider.unavailable")]
    public async Task Create_PluginAnswer_MappedToError(HttpStatusCode status, string body, string code)
    {
        _keycloak.Status = status;
        _keycloak.Body = body;

        var result = await Create().CreateAsync(new NewProjectApp("orders", "Заказы", null, []), default);

        Assert.Equal(code, result.Error.Messages[0].Code);
    }

    [Fact]
    public async Task Create_Rejected_KeepsFieldAndMessage()
    {
        _keycloak.Status = HttpStatusCode.BadRequest;
        _keycloak.Body = """{ "error": "invalid", "field": "webUrls", "message": "Адрес небезопасен." }""";

        var message = (await Create().CreateAsync(new NewProjectApp("orders", "Заказы", null, ["http://evil.example"]), default)).Error.Messages[0];

        Assert.Equal(("webUrls", "Адрес небезопасен."), (message.InvalidField, message.Message));
    }

    [Fact]
    public async Task List_NotJson_Unavailable_NotException()
    {
        _keycloak.Body = "<html>proxy error</html>";

        Assert.Equal("auth.provider.unavailable", (await Create().ListAsync(default)).Error.Messages[0].Code);
    }

    [Fact]
    public async Task KeycloakUnreachable_Unavailable_NotException()
    {
        _keycloak.Unreachable = true;

        Assert.Equal("auth.provider.unavailable", (await Create().ListAsync(default)).Error.Messages[0].Code);
    }

    public void Dispose() => _keycloak.Dispose();

    private IProjectApps Create()
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Authentication:Authority"] = "http://localhost:8180/realms/shop",
            ["Authentication:MetadataAddress"] = "http://keycloak:8180/realms/shop/.well-known/openid-configuration",
            ["Authentication:Audience"] = "auth-api",
            ["Authentication:RequireHttpsMetadata"] = "false",
            ["Keycloak:ClientId"] = "auth-bff",
            ["Keycloak:ClientSecret"] = "test-secret",
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions<JwtAuthenticationOptions>().Bind(configuration.GetSection(JwtAuthenticationOptions.SECTION_NAME));
        services.AddInfrastructureKeycloak(configuration);
        services.ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(() => _keycloak));
        return services.BuildServiceProvider().GetRequiredService<IProjectApps>();
    }

    /// <summary>Discovery, токен служебной учётки и плагин приложений. Discovery и ключи realm в журнал вызовов не попадают.</summary>
    private sealed class FakePlugin : HttpMessageHandler
    {
        private const string DISCOVERY = $$"""
            {
              "issuer": "http://localhost:8180/realms/shop",
              "token_endpoint": "{{REALM}}/protocol/openid-connect/token",
              "jwks_uri": "{{REALM}}/protocol/openid-connect/certs"
            }
            """;

        public List<Call> Calls { get; } = [];

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public string Body { get; set; } = """[]""";

        public bool Unreachable { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url.EndsWith("/.well-known/openid-configuration", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, DISCOVERY);
            }

            if (url.EndsWith("/certs", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, """{ "keys": [] }""");
            }

            if (Unreachable)
            {
                throw new HttpRequestException("connection refused");
            }

            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Calls.Add(new Call(request.Method.Method, url, request.Headers.Authorization?.Parameter, body));
            return url.EndsWith("/protocol/openid-connect/token", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, """{ "access_token": "service-account-token", "expires_in": 300 }""")
                : Json(Status, Body);
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        public sealed record Call(string Method, string Url, string? Bearer, string Body);
    }
}
