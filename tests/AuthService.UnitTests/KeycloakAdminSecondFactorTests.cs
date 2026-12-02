using System.Net;
using System.Text;
using System.Text.Json;
using AuthService.Core.Abstractions;
using AuthService.Infrastructure.Keycloak;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PlatformAuth;
using SharedKernel;
using Xunit;

namespace AuthService.UnitTests;

// Плагин Keycloak (требование второго фактора для ролей с правами управления) подменён HTTP-заглушкой: какие запросы уходят и как разбираются ответы.
public sealed class KeycloakAdminSecondFactorTests : IDisposable
{
    private const string REALM = "http://keycloak:8180/realms/shop";
    private const string SETTINGS = $"{REALM}/platform-admin-mfa/settings";

    private readonly FakePlugin _keycloak = new();

    [Fact]
    public async Task Get_ByServiceAccountToken()
    {
        AdminSecondFactorSettings settings = (await CreateSettings().GetAsync(default)).Value;

        Assert.Equal(new AdminSecondFactorSettings(true), settings);
        FakePlugin.Call get = _keycloak.Calls[1];
        Assert.Equal(("GET", SETTINGS, "service-account-token"), (get.Method, get.Url, get.Bearer));
    }

    [Fact]
    public async Task Set_PutsEnabled()
    {
        Assert.True((await CreateSettings().SetAsync(new AdminSecondFactorSettings(false), default)).IsSuccess);

        FakePlugin.Call put = _keycloak.Calls[1];
        Assert.Equal(("PUT", SETTINGS), (put.Method, put.Url));
        using JsonDocument body = JsonDocument.Parse(put.Body);
        Assert.False(body.RootElement.GetProperty("enabled").GetBoolean());
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "second_factor_settings.not_permitted")]
    [InlineData(HttpStatusCode.NotFound, "second_factor_settings.not_installed")]
    [InlineData(HttpStatusCode.BadGateway, "auth.provider.unavailable")]
    public async Task Refused_ErrorByStatus(HttpStatusCode status, string code)
    {
        _keycloak.Status = status;

        Assert.Equal(code, (await CreateSettings().GetAsync(default)).Error.Messages[0].Code);
    }

    [Fact]
    public async Task BadRequest_PluginMessage()
    {
        _keycloak.Status = HttpStatusCode.BadRequest;
        _keycloak.Body = """{ "error": "Не указано, включено ли требование." }""";

        Error error = (await CreateSettings().GetAsync(default)).Error;

        Assert.Equal(("second_factor_settings.invalid", "Не указано, включено ли требование."), (error.Messages[0].Code, error.Messages[0].Message));
    }

    public void Dispose() => _keycloak.Dispose();

    private IProjectAdminSecondFactor CreateSettings()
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
        return services.BuildServiceProvider().GetRequiredService<IProjectAdminSecondFactor>();
    }

    /// <summary>Discovery, токен служебной учётки и плагин требования второго фактора. Discovery и ключи realm в журнал вызовов не попадают.</summary>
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

        public string Body { get; set; } = """{ "enabled": true }""";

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
