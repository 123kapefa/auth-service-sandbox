using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Core.Abstractions;
using AuthService.Domain.AuditLog;
using AuthService.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>Госуслуги (ЕСИА) из админки: настройки и проверка подключения — только админ проекта; токен сервиса подписи не возвращается и не пишется; включить можно после проверки.</summary>
public sealed class ExternalLoginEsiaTests : IClassFixture<AuthServiceWebFactory>
{
    private const string PATH = "/auth/admin/external-login/esia";
    private const string TOKEN = "signer-token-0123456789";
    private static readonly string Hash = new('A', 64);

    private readonly AuthServiceWebFactory _factory;

    public ExternalLoginEsiaTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        factory.ExternalLogin.Reset();
        factory.AuditLog.Reset();
    }

    private static object Create(string? token = TOKEN) =>
        new { clientId = " MYSYS ", signerUrl = " https://signer.example.com/sign ", signerToken = token, certificateHash = Hash, environment = "test" };

    [Fact]
    public async Task List_ContainsEsia_NotConfigured()
    {
        JsonElement list = await ResultAsync(await SendAsync(HttpMethod.Get, path: "/auth/admin/external-login"));

        JsonElement esia = list[1];
        Assert.Equal("esia", esia.GetProperty("alias").GetString());
        Assert.False(esia.GetProperty("configured").GetBoolean());
        Assert.False(esia.GetProperty("signerTokenSet").GetBoolean());
    }

    [Fact]
    public async Task Create_SavedDisabled_TrimmedAndTokenNeverReturnedOrAudited()
    {
        HttpResponseMessage response = await SendAsync(HttpMethod.Put, Create());

        string raw = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(TOKEN, raw, StringComparison.Ordinal);
        using JsonDocument body = JsonDocument.Parse(raw);
        JsonElement provider = body.RootElement.GetProperty("result");
        Assert.Equal(("MYSYS", "https://signer.example.com/sign", "test", false, true, true), (
            provider.GetProperty("clientId").GetString(), provider.GetProperty("signerUrl").GetString(), provider.GetProperty("environment").GetString(),
            provider.GetProperty("enabled").GetBoolean(), provider.GetProperty("signerTokenSet").GetBoolean(), provider.GetProperty("configured").GetBoolean()));
        Assert.Equal(TOKEN, _factory.ExternalLogin.EsiaToken);
        AuditEntry entry = Assert.Single(_factory.AuditLog.Entries);
        Assert.Equal((AuditActions.PROJECT_EXTERNAL_LOGIN_CHANGED, "esia"), (entry.Action, entry.ObjectName));
        Assert.DoesNotContain(TOKEN, entry.Changes, StringComparison.Ordinal);
        using JsonDocument changes = JsonDocument.Parse(entry.Changes);
        Assert.True(changes.RootElement.GetProperty("tokenChanged").GetBoolean());
        Assert.Equal("https://signer.example.com/sign", changes.RootElement.GetProperty("signerUrl").GetProperty("new").GetString());
    }

    [Fact]
    public async Task Enable_WithoutCheck_Refused_NotAudited()
    {
        await ResultAsync(await SendAsync(HttpMethod.Put, Create()));
        _factory.AuditLog.Reset();

        HttpResponseMessage response = await SendAsync(HttpMethod.Put, new { enabled = true });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("externalLogin.invalid", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.False(_factory.ExternalLogin.EsiaEnabled);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task Check_Passed_ThenEnable_Works_AndChangeResetsTheCheck()
    {
        await ResultAsync(await SendAsync(HttpMethod.Put, Create()));
        _factory.AuditLog.Reset();

        JsonElement check = await ResultAsync(await SendAsync(HttpMethod.Post, path: $"{PATH}/check"));

        Assert.True(check.GetProperty("ok").GetBoolean());
        Assert.Equal(["signer", "signature", "certificate"], check.GetProperty("steps").EnumerateArray().Select(step => step.GetProperty("id").GetString()));
        Assert.NotEqual(JsonValueKind.Null, check.GetProperty("checkedAt").ValueKind);
        AuditEntry checkEntry = Assert.Single(_factory.AuditLog.Entries);
        Assert.Equal(AuditActions.PROJECT_EXTERNAL_LOGIN_CHECKED, checkEntry.Action);
        Assert.DoesNotContain(TOKEN, checkEntry.Changes, StringComparison.Ordinal);

        JsonElement enabled = await ResultAsync(await SendAsync(HttpMethod.Put, new { enabled = true }));
        Assert.True(enabled.GetProperty("enabled").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, enabled.GetProperty("checkedAt").ValueKind);

        JsonElement changed = await ResultAsync(await SendAsync(HttpMethod.Put, new { certificateHash = new string('B', 64) }));
        Assert.True(changed.GetProperty("enabled").GetBoolean(), "уже включённый вход из-за правки не выключается");
        Assert.Equal(JsonValueKind.Null, changed.GetProperty("checkedAt").ValueKind);
    }

    [Fact]
    public async Task Check_Failed_ReportsFailedStep_NoCheckedAt_AuditedWithStepIds()
    {
        await ResultAsync(await SendAsync(HttpMethod.Put, Create()));
        _factory.AuditLog.Reset();
        _factory.ExternalLogin.EsiaCheckFailsAt = "signature";

        JsonElement check = await ResultAsync(await SendAsync(HttpMethod.Post, path: $"{PATH}/check"));

        Assert.False(check.GetProperty("ok").GetBoolean());
        Assert.Equal(["signer", "signature"], check.GetProperty("steps").EnumerateArray().Select(step => step.GetProperty("id").GetString()));
        Assert.Equal("failed", check.GetProperty("steps")[1].GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, check.GetProperty("checkedAt").ValueKind);
        using JsonDocument changes = JsonDocument.Parse(Assert.Single(_factory.AuditLog.Entries).Changes);
        Assert.False(changes.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("signature", changes.RootElement.GetProperty("failedSteps")[0].GetString());
    }

    [Fact]
    public async Task Enable_WithExplicitBypass_Allowed_AuditedAsWithoutCheck()
    {
        await ResultAsync(await SendAsync(HttpMethod.Put, Create()));
        _factory.AuditLog.Reset();

        JsonElement enabled = await ResultAsync(await SendAsync(HttpMethod.Put, new { enabled = true, skipCheck = true }));

        Assert.True(enabled.GetProperty("enabled").GetBoolean());
        using JsonDocument changes = JsonDocument.Parse(Assert.Single(_factory.AuditLog.Entries).Changes);
        Assert.True(changes.RootElement.GetProperty("withoutCheck").GetBoolean());
    }

    [Fact]
    public async Task EnvironmentAndHash_AreNormalized_BeforeTheyReachKeycloak()
    {
        await ResultAsync(await SendAsync(HttpMethod.Put, new { clientId = "MYSYS", signerUrl = "https://signer.example.com/sign", certificateHash = new string('a', 64), environment = " TEST " }));

        Assert.Equal(("test", new string('A', 64)), (_factory.ExternalLogin.EsiaEnvironment, _factory.ExternalLogin.EsiaHash));
    }

    [Fact]
    public async Task Audit_RecordsRemovedToken_AndWhetherTheCheckSurvived()
    {
        await ResultAsync(await SendAsync(HttpMethod.Put, Create()));
        _factory.AuditLog.Reset();

        await ResultAsync(await SendAsync(HttpMethod.Put, new { removeSignerToken = true }));

        using JsonDocument changes = JsonDocument.Parse(Assert.Single(_factory.AuditLog.Entries).Changes);
        Assert.True(changes.RootElement.GetProperty("tokenRemoved").GetBoolean());
        Assert.False(changes.RootElement.GetProperty("tokenChanged").GetBoolean());
        Assert.False(changes.RootElement.GetProperty("skipCheck").GetBoolean());
        Assert.True(changes.RootElement.TryGetProperty("checkedAt", out _));
        Assert.DoesNotContain(TOKEN, changes.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveAndCheck_OverLimit_429_PerPerson()
    {
        using WebApplicationFactory<Program> limited = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:Enabled", "true");
            builder.UseSetting("RateLimiting:ExternalLogin:PermitLimit", "2");
        });
        using HttpClient admin = limited.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _factory.CreateToken(TestUser.AdminInAdminMode));
        await ResultAsync(await admin.PutAsJsonAsync(new Uri(PATH, UriKind.Relative), Create()));

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync(new Uri($"{PATH}/check", UriKind.Relative), null)).StatusCode);
        using HttpResponseMessage rejected = await admin.PostAsync(new Uri($"{PATH}/check", UriKind.Relative), null);

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.NotEmpty(rejected.Headers.GetValues("Retry-After"));
        Assert.Equal(1, _factory.ExternalLogin.EsiaChecks);
    }

    [Fact]
    public async Task Check_BeforeSave_Rejected()
    {
        HttpResponseMessage response = await SendAsync(HttpMethod.Post, path: $"{PATH}/check");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task RemoveToken_AndBlankFieldsKeepPrevious()
    {
        await ResultAsync(await SendAsync(HttpMethod.Put, Create()));

        JsonElement kept = await ResultAsync(await SendAsync(HttpMethod.Put, new { clientId = "", signerUrl = "  ", signerToken = "" }));
        Assert.True(kept.GetProperty("signerTokenSet").GetBoolean());
        Assert.Equal("MYSYS", kept.GetProperty("clientId").GetString());

        JsonElement removed = await ResultAsync(await SendAsync(HttpMethod.Put, new { removeSignerToken = true }));
        Assert.False(removed.GetProperty("signerTokenSet").GetBoolean());
        Assert.Null(_factory.ExternalLogin.EsiaToken);
    }

    public static TheoryData<string, string, string> Invalid => new()
    {
        { "clientId", """{ "clientId": "with space" }""", "invalid.format" },
        { "clientId", """{ "clientId": "кириллица" }""", "invalid.format" },
        { "clientId", $$"""{ "clientId": "{{new string('a', 101)}}" }""", "length.is.invalid" },
        { "signerUrl", """{ "signerUrl": "not a url" }""", "invalid.format" },
        { "signerUrl", """{ "signerUrl": "ftp://signer.example.com/sign" }""", "invalid.format" },
        { "signerUrl", """{ "signerUrl": "file:///etc/passwd" }""", "invalid.format" },
        { "signerUrl", """{ "signerUrl": "https://user:pass@signer.example.com/sign" }""", "invalid.format" },
        { "signerUrl", """{ "signerUrl": "https://signer.example.com/sign?key=secret" }""", "invalid.format" },
        { "signerUrl", """{ "signerUrl": "https://signer.example.com/sign#frag" }""", "invalid.format" },
        { "removeSignerToken", """{ "signerToken": "signer-token-0123456789", "removeSignerToken": true }""", "invalid.format" },
        { "signerUrl", $$"""{ "signerUrl": "https://{{new string('a', 300)}}.example/sign" }""", "length.is.invalid" },
        { "signerToken", """{ "signerToken": "short" }""", "length.is.invalid" },
        { "signerToken", """{ "signerToken": "has space inside token!!" }""", "invalid.format" },
        { "signerToken", """{ "signerToken": "${vault.key}1234567890" }""", "invalid.format" },
        { "signerToken", $$"""{ "signerToken": "{{new string('a', 501)}}" }""", "length.is.invalid" },
        { "certificateHash", """{ "certificateHash": "not-a-hash" }""", "invalid.format" },
        { "certificateHash", """{ "certificateHash": "ABCD" }""", "invalid.format" },
        { "environment", """{ "environment": "staging" }""", "invalid.format" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task Save_Invalid_BadRequest_NothingSaved(string field, string body, string code)
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.AdminInAdminMode);
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        HttpResponseMessage response = await client.PutAsync(new Uri(PATH, UriKind.Relative), content);

        string raw = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument error = JsonDocument.Parse(raw);
        JsonElement message = error.RootElement.GetProperty("error").GetProperty("messages")[0];
        Assert.Equal((code, field), (message.GetProperty("code").GetString(), message.GetProperty("invalidField").GetString()));
        Assert.DoesNotContain("vault.key", raw, StringComparison.Ordinal);
        Assert.Equal(0, _factory.ExternalLogin.Writes);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task PluginRejection_PassedThroughWithField_NotAudited()
    {
        _factory.ExternalLogin.Failure = ExternalLoginErrors.Rejected("Адрес сервиса подписи не может указывать на сам сервер входа (localhost).", "signerUrl");

        HttpResponseMessage response = await SendAsync(HttpMethod.Put, new { clientId = "MYSYS", signerUrl = "http://localhost/sign", certificateHash = Hash, environment = "test" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("signerUrl", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task KeycloakRefused_Error_ForSaveAndCheck()
    {
        _factory.ExternalLogin.Failure = ExternalLoginErrors.NotPermitted();

        Assert.Equal(HttpStatusCode.InternalServerError, (await SendAsync(HttpMethod.Put, Create())).StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, (await SendAsync(HttpMethod.Post, path: $"{PATH}/check")).StatusCode);
        Assert.Empty(_factory.AuditLog.Entries);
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

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Put, Create(), caller)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, caller: caller, path: $"{PATH}/check")).StatusCode);
        Assert.Equal(0, _factory.ExternalLogin.Writes);
        Assert.Equal(0, _factory.ExternalLogin.EsiaChecks);
    }

    [Fact]
    public async Task Anonymous_Unauthorized()
    {
        using HttpClient client = _factory.CreateClientFor(null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(new Uri($"{PATH}/check", UriKind.Relative), null)).StatusCode);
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
