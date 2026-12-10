using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Core.Abstractions;
using AuthService.Domain.AuditLog;
using AuthService.IntegrationTests.Infrastructure;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>Внешний вход из админки: состояние и сохранение Яндекса ID — только админ проекта; секрет не возвращается и не пишется в журнал; плагин Keycloak подменён.</summary>
public sealed class ExternalLoginTests : IClassFixture<AuthServiceWebFactory>
{
    private const string PATH = "/auth/admin/external-login";
    private const string SECRET = "s3cr3t-value-12345678";

    private readonly AuthServiceWebFactory _factory;

    public ExternalLoginTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        factory.ExternalLogin.Reset();
        factory.AuditLog.Reset();
    }

    [Fact]
    public async Task List_NotConfigured_ShowsYandexWithCallback()
    {
        JsonElement list = await ResultAsync(await SendAsync(HttpMethod.Get));

        Assert.Equal(["yandex", "esia"], list.EnumerateArray().Select(provider => provider.GetProperty("alias").GetString()));
        JsonElement yandex = list[0];
        Assert.Equal("yandex", yandex.GetProperty("alias").GetString());
        Assert.False(yandex.GetProperty("configured").GetBoolean());
        Assert.False(yandex.GetProperty("enabled").GetBoolean());
        Assert.False(yandex.GetProperty("secretSet").GetBoolean());
        Assert.Equal(FakeProjectExternalLogin.CALLBACK, yandex.GetProperty("callbackUrl").GetString());
    }

    [Fact]
    public async Task Save_First_CreatesEnabled_SecretNeverInResponseOrAudit()
    {
        HttpResponseMessage response = await SendAsync(HttpMethod.Put, new { clientId = " my-client ", clientSecret = SECRET }, path: $"{PATH}/yandex");

        string raw = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(SECRET, raw, StringComparison.Ordinal);
        using JsonDocument body = JsonDocument.Parse(raw);
        JsonElement provider = body.RootElement.GetProperty("result");
        Assert.Equal(("my-client", true, true, true, "5678"), (
            provider.GetProperty("clientId").GetString(), provider.GetProperty("configured").GetBoolean(), provider.GetProperty("enabled").GetBoolean(),
            provider.GetProperty("secretSet").GetBoolean(), provider.GetProperty("secretHint").GetString()));
        Assert.Equal((SECRET, "my-client"), (_factory.ExternalLogin.Secret, _factory.ExternalLogin.ClientId));
        AuditEntry entry = Assert.Single(_factory.AuditLog.Entries);
        Assert.Equal((AuditActions.PROJECT_EXTERNAL_LOGIN_CHANGED, AuditActions.PROJECT_OBJECT, "yandex"), (entry.Action, entry.ObjectType, entry.ObjectName));
        Assert.DoesNotContain(SECRET, entry.Changes, StringComparison.Ordinal);
        using JsonDocument changes = JsonDocument.Parse(entry.Changes);
        Assert.True(changes.RootElement.GetProperty("secretChanged").GetBoolean());
        Assert.True(changes.RootElement.GetProperty("enabled").GetProperty("new").GetBoolean());
    }

    [Fact]
    public async Task Save_BlankFields_KeepPreviousSecretAndClientId()
    {
        await ResultAsync(await SendAsync(HttpMethod.Put, new { clientId = "my-client", clientSecret = SECRET }, path: $"{PATH}/yandex"));
        _factory.AuditLog.Reset();

        await ResultAsync(await SendAsync(HttpMethod.Put, new { clientId = "", clientSecret = "", enabled = false }, path: $"{PATH}/yandex"));

        Assert.Equal((SECRET, "my-client", false), (_factory.ExternalLogin.Secret, _factory.ExternalLogin.ClientId, _factory.ExternalLogin.Enabled));
        Assert.Null(_factory.ExternalLogin.SecretsReceived[^1]);
        using JsonDocument changes = JsonDocument.Parse(Assert.Single(_factory.AuditLog.Entries).Changes);
        Assert.False(changes.RootElement.GetProperty("secretChanged").GetBoolean());
        Assert.False(changes.RootElement.GetProperty("enabled").GetProperty("new").GetBoolean());
        Assert.True(changes.RootElement.GetProperty("enabled").GetProperty("old").GetBoolean());
    }

    [Fact]
    public async Task Save_NewSecret_Replaces_AuditedAsChangedWithoutValue()
    {
        await ResultAsync(await SendAsync(HttpMethod.Put, new { clientId = "my-client", clientSecret = SECRET }, path: $"{PATH}/yandex"));
        _factory.AuditLog.Reset();

        await ResultAsync(await SendAsync(HttpMethod.Put, new { clientSecret = "another-secret-9999" }, path: $"{PATH}/yandex"));

        Assert.Equal("another-secret-9999", _factory.ExternalLogin.Secret);
        AuditEntry entry = Assert.Single(_factory.AuditLog.Entries);
        Assert.DoesNotContain("another-secret-9999", entry.Changes, StringComparison.Ordinal);
        Assert.DoesNotContain(SECRET, entry.Changes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Save_SecretIsPassedAsIs_NotTrimmed()
    {
        await ResultAsync(await SendAsync(HttpMethod.Put, new { clientId = "c", clientSecret = SECRET }, path: $"{PATH}/yandex"));

        Assert.Equal(SECRET, _factory.ExternalLogin.SecretsReceived.Single());
    }

    [Fact]
    public async Task Save_EnableWithoutSecret_PluginRefuses_NotAudited()
    {
        HttpResponseMessage response = await SendAsync(HttpMethod.Put, new { enabled = true }, path: $"{PATH}/yandex");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("externalLogin.invalid", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(_factory.AuditLog.Entries);
        Assert.Equal(0, _factory.ExternalLogin.Writes);
    }

    public static TheoryData<string, string, string> Invalid => new()
    {
        { "clientId", """{ "clientId": "with space", "clientSecret": "s3cr3t-value-12345678" }""", "invalid.format" },
        { "clientId", """{ "clientId": "кириллица", "clientSecret": "s3cr3t-value-12345678" }""", "invalid.format" },
        { "clientId", $$"""{ "clientId": "{{new string('a', 101)}}", "clientSecret": "s3cr3t-value-12345678" }""", "length.is.invalid" },
        { "clientSecret", """{ "clientId": "c", "clientSecret": "short" }""", "length.is.invalid" },
        { "clientSecret", """{ "clientId": "c", "clientSecret": "1234567890" }""", "length.is.invalid" },
        { "clientSecret", """{ "clientId": "c", "clientSecret": "                    " }""", "invalid.format" },
        { "clientSecret", $$"""{ "clientId": "c", "clientSecret": "{{new string('a', 201)}}" }""", "length.is.invalid" },
        { "clientSecret", """{ "clientId": "c", "clientSecret": "has space inside!" }""", "invalid.format" },
        { "clientSecret", """{ "clientId": "c", "clientSecret": "line\nbreak123456789" }""", "invalid.format" },
        { "clientSecret", """{ "clientId": "c", "clientSecret": "${vault.key}1234567890" }""", "invalid.format" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task Save_Invalid_BadRequest_NothingSaved_ErrorDoesNotEchoSecret(string field, string body, string code)
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.AdminInAdminMode);
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        HttpResponseMessage response = await client.PutAsync(new Uri($"{PATH}/yandex", UriKind.Relative), content);

        string raw = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument error = JsonDocument.Parse(raw);
        JsonElement message = error.RootElement.GetProperty("error").GetProperty("messages")[0];
        Assert.Equal((code, field), (message.GetProperty("code").GetString(), message.GetProperty("invalidField").GetString()));
        Assert.DoesNotContain("short", message.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("vault.key", raw, StringComparison.Ordinal);
        Assert.Equal(0, _factory.ExternalLogin.Writes);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Theory]
    [InlineData("""{ "clientId": "c", "clientSecret": "s3cr3t-value-12345678", "enabled": "abc" }""")]
    [InlineData("""{ "clientId": "c", "clientSecret": "s3cr3t-value-12345678", "enabled": """)]
    [InlineData("""{ "clientSecret": 12345678901234567890 }""")]
    public async Task Save_BrokenBody_BadRequest_NoSecretInAnswer(string body)
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.AdminInAdminMode);
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        HttpResponseMessage response = await client.PutAsync(new Uri($"{PATH}/yandex", UriKind.Relative), content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        string raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(SECRET, raw, StringComparison.Ordinal);
        Assert.Equal(0, _factory.ExternalLogin.Writes);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Theory]
    [InlineData("ghost")]
    [InlineData("YANDEX")]
    public async Task Save_UnknownProvider_NotFound(string alias)
    {
        HttpResponseMessage response = await SendAsync(HttpMethod.Put, new { clientId = "c", clientSecret = SECRET }, path: $"{PATH}/{alias}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("externalLogin.unknown_provider", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0, _factory.ExternalLogin.Writes);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task Save_KeycloakRefused_Error_NotAudited()
    {
        _factory.ExternalLogin.Failure = ExternalLoginErrors.NotPermitted();

        HttpResponseMessage response = await SendAsync(HttpMethod.Put, new { clientId = "c", clientSecret = SECRET }, path: $"{PATH}/yandex");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        string raw = await response.Content.ReadAsStringAsync();
        Assert.Contains("externalLogin.not_permitted", raw, StringComparison.Ordinal);
        Assert.DoesNotContain(SECRET, raw, StringComparison.Ordinal);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task List_KeycloakUnavailable_Error()
    {
        _factory.ExternalLogin.Failure = IdentityProviderErrors.Unavailable();

        Assert.Equal(HttpStatusCode.InternalServerError, (await SendAsync(HttpMethod.Get)).StatusCode);
    }

    public static TheoryData<string> NotProjectAdmins => new() { "manager", "admin-in-customer-mode", "customer" };

    [Theory]
    [MemberData(nameof(NotProjectAdmins))]
    public async Task NotProjectAdmin_Forbidden(string who)
    {
        TestUser caller = who switch
        {
            "manager" => TestUser.ManagerInManagerMode,
            "admin-in-customer-mode" => TestUser.AdminInCustomerMode,
            _ => TestUser.Customer,
        };

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, caller: caller)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Put, new { clientId = "c", clientSecret = SECRET }, caller, $"{PATH}/yandex")).StatusCode);
        Assert.Equal(0, _factory.ExternalLogin.Writes);
    }

    [Fact]
    public async Task Anonymous_Unauthorized()
    {
        using HttpClient client = _factory.CreateClientFor(null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri(PATH, UriKind.Relative))).StatusCode);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, object? body = null, TestUser? caller = null, string path = PATH)
    {
        using HttpClient client = _factory.CreateClientFor(caller ?? TestUser.AdminInAdminMode);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ResultAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        Assert.Equal(expected, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("result").Clone();
    }
}
