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

// Плагин Keycloak (поле номера проекта) подменён HTTP-заглушкой: какие запросы уходят и как разбираются ответы.
public sealed class KeycloakPhoneSettingsTests : IDisposable
{
    private const string REALM = "http://keycloak:8180/realms/shop";
    private const string SETTINGS = $"{REALM}/platform-phone/settings";

    private readonly FakePlugin _keycloak = new();

    [Fact]
    public async Task Get_ByServiceAccountToken_CountriesAndCatalog()
    {
        ProjectPhoneSettings settings = (await CreatePhone().GetAsync(default)).Value;

        Assert.Equal("BY", settings.DefaultCountry);
        Assert.Equal([new ProjectPhoneCountry("RU", "Россия", "7")], settings.Countries);
        Assert.Equal(2, settings.Catalog.Count);
        FakePlugin.Call get = _keycloak.Calls[1];
        Assert.Equal(("GET", SETTINGS, "service-account-token"), (get.Method, get.Url, get.Bearer));
    }

    [Fact]
    public async Task Set_PutsOnlyDefaultCountry()
    {
        Assert.True((await CreatePhone().SetAsync("KZ", default)).IsSuccess);

        FakePlugin.Call put = _keycloak.Calls[1];
        Assert.Equal(("PUT", SETTINGS), (put.Method, put.Url));
        using JsonDocument body = JsonDocument.Parse(put.Body);
        Assert.Equal("KZ", body.RootElement.GetProperty("defaultCountry").GetString());
        Assert.False(body.RootElement.TryGetProperty("countries", out _));
        Assert.False(body.RootElement.TryGetProperty("catalog", out _));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "phone.not_permitted")]
    [InlineData(HttpStatusCode.NotFound, "phone.not_installed")]
    [InlineData(HttpStatusCode.BadGateway, "auth.provider.unavailable")]
    public async Task Refused_ErrorByStatus(HttpStatusCode status, string code)
    {
        _keycloak.Status = status;

        Assert.Equal(code, (await CreatePhone().GetAsync(default)).Error.Messages[0].Code);
    }

    [Fact]
    public async Task BadRequest_PluginMessage()
    {
        _keycloak.Status = HttpStatusCode.BadRequest;
        _keycloak.Body = """{ "error": "Неизвестная страна: XX." }""";

        Error error = (await CreatePhone().SetAsync("XX", default)).Error;

        Assert.Equal(("phone.invalid", "Неизвестная страна: XX."), (error.Messages[0].Code, error.Messages[0].Message));
    }

    public void Dispose() => _keycloak.Dispose();

    private IProjectPhone CreatePhone()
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
        return services.BuildServiceProvider().GetRequiredService<IProjectPhone>();
    }

    /// <summary>Discovery, токен служебной учётки и плагин поля номера. Discovery и ключи realm в журнал вызовов не попадают.</summary>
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

        public string Body { get; set; } = """
            {
              "defaultCountry": "BY",
              "countries": [ { "code": "RU", "name": "Россия", "dial": "7" } ],
              "catalog": [ { "code": "RU", "name": "Россия", "dial": "7" }, { "code": "BY", "name": "Беларусь", "dial": "375" } ]
            }
            """;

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
