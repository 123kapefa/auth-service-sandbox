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

// Плагин Keycloak platform-external-login подменён HTTP-заглушкой: какие запросы уходят и как разбираются ответы.
public sealed class KeycloakProjectExternalLoginTests : IDisposable
{
    private const string REALM = "http://keycloak:8180/realms/shop";
    private const string PROVIDER = $"{REALM}/platform-external-login/providers/yandex";
    private const string SECRET = "s3cr3t-value-12345678";

    private readonly FakePlugin _keycloak = new();

    [Fact]
    public async Task Get_ByServiceAccountToken_Parsed()
    {
        _keycloak.Body = """{ "alias": "yandex", "configured": true, "enabled": true, "clientId": "my-client", "secretSet": true, "secretHint": "5678", "secretUpdatedAt": "2026-12-09T10:00:00Z", "callbackUrl": "https://kc.example.com/realms/shop/broker/yandex/endpoint" }""";

        ExternalLoginProvider provider = (await Create().GetAsync("yandex", default)).Value;

        Assert.Equal(("yandex", true, true, "my-client", true, "5678"), (provider.Alias, provider.Configured, provider.Enabled, provider.ClientId, provider.SecretSet, provider.SecretHint));
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero), provider.SecretUpdatedAt);
        Assert.Equal("https://kc.example.com/realms/shop/broker/yandex/endpoint", provider.CallbackUrl);
        FakePlugin.Call get = _keycloak.Calls[1];
        Assert.Equal(("GET", PROVIDER, "service-account-token"), (get.Method, get.Url, get.Bearer));
    }

    [Fact]
    public async Task Get_NotConfigured_NullsAreFine()
    {
        _keycloak.Body = """{ "alias": "yandex", "configured": false, "enabled": false, "clientId": null, "secretSet": false, "secretHint": null, "secretUpdatedAt": null, "callbackUrl": "https://kc/x" }""";

        ExternalLoginProvider provider = (await Create().GetAsync("yandex", default)).Value;

        Assert.False(provider.Configured);
        Assert.Null(provider.ClientId);
        Assert.Null(provider.SecretUpdatedAt);
    }

    [Fact]
    public async Task Save_SendsFieldsAsIs_SecretNotTrimmed()
    {
        _keycloak.Body = """{ "alias": "yandex", "configured": true, "enabled": true, "clientId": "my-client", "secretSet": true, "secretHint": "5678", "callbackUrl": "https://kc/x" }""";

        await Create().SaveAsync("yandex", new SaveExternalLogin("my-client", SECRET, true), default);

        FakePlugin.Call put = _keycloak.Calls[1];
        Assert.Equal(("PUT", PROVIDER, "service-account-token"), (put.Method, put.Url, put.Bearer));
        using JsonDocument body = JsonDocument.Parse(put.Body);
        Assert.Equal(("my-client", SECRET, true), (
            body.RootElement.GetProperty("clientId").GetString(), body.RootElement.GetProperty("clientSecret").GetString(), body.RootElement.GetProperty("enabled").GetBoolean()));
    }

    [Fact]
    public async Task Save_NothingToChange_NullsSent()
    {
        _keycloak.Body = """{ "alias": "yandex", "configured": true, "enabled": false, "clientId": "c", "secretSet": true, "callbackUrl": "https://kc/x" }""";

        await Create().SaveAsync("yandex", new SaveExternalLogin(null, null, false), default);

        using JsonDocument body = JsonDocument.Parse(_keycloak.Calls[1].Body);
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("clientSecret").ValueKind);
        Assert.False(body.RootElement.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task AliasIsEscapedInPath()
    {
        _keycloak.Body = """{ "alias": "x" }""";

        await Create().GetAsync("a/b?c", default);

        Assert.Equal($"{REALM}/platform-external-login/providers/a%2Fb%3Fc", _keycloak.Calls[1].Url);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "", "externalLogin.not_permitted")]
    [InlineData(HttpStatusCode.Unauthorized, "", "externalLogin.not_permitted")]
    [InlineData(HttpStatusCode.NotFound, "", "externalLogin.not_installed")]
    [InlineData(HttpStatusCode.NotFound, """{ "error": "not_found" }""", "externalLogin.unknown_provider")]
    [InlineData(HttpStatusCode.Conflict, """{ "error": "exists" }""", "externalLogin.exists")]
    [InlineData(HttpStatusCode.BadRequest, """{ "error": "invalid", "field": "clientSecret", "message": "Секрет слишком короткий." }""", "externalLogin.invalid")]
    [InlineData(HttpStatusCode.InternalServerError, """{ "error": "not_configured", "message": "нет сценариев" }""", "externalLogin.not_configured")]
    [InlineData(HttpStatusCode.InternalServerError, "", "auth.provider.unavailable")]
    [InlineData(HttpStatusCode.BadGateway, "<html>proxy</html>", "auth.provider.unavailable")]
    public async Task Save_PluginAnswer_MappedToError(HttpStatusCode status, string body, string code)
    {
        _keycloak.Status = status;
        _keycloak.Body = body;

        var result = await Create().SaveAsync("yandex", new SaveExternalLogin("c", SECRET, null), default);

        Assert.Equal(code, result.Error.Messages[0].Code);
    }

    [Fact]
    public async Task Save_Rejected_KeepsFieldAndMessage_NoSecretInError()
    {
        _keycloak.Status = HttpStatusCode.BadRequest;
        _keycloak.Body = """{ "error": "invalid", "field": "clientSecret", "message": "Секрет — от 16 знаков." }""";

        var error = (await Create().SaveAsync("yandex", new SaveExternalLogin("c", SECRET, null), default)).Error;

        Assert.Equal(("clientSecret", "Секрет — от 16 знаков."), (error.Messages[0].InvalidField, error.Messages[0].Message));
        Assert.DoesNotContain(SECRET, JsonSerializer.Serialize(error.Messages), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Get_NotJson_Unavailable_NotException()
    {
        _keycloak.Body = "<html>proxy error</html>";

        Assert.Equal("auth.provider.unavailable", (await Create().GetAsync("yandex", default)).Error.Messages[0].Code);
    }

    [Fact]
    public async Task KeycloakUnreachable_Unavailable_NotException()
    {
        _keycloak.Unreachable = true;

        Assert.Equal("auth.provider.unavailable", (await Create().GetAsync("yandex", default)).Error.Messages[0].Code);
    }

    public void Dispose() => _keycloak.Dispose();

    private IProjectExternalLogin Create()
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
        return services.BuildServiceProvider().GetRequiredService<IProjectExternalLogin>();
    }

    /// <summary>Discovery, токен служебной учётки и плагин внешнего входа. Discovery и ключи realm в журнал вызовов не попадают.</summary>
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
