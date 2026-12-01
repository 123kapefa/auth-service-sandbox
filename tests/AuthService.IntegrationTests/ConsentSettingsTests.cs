using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Core.Abstractions;
using AuthService.Domain.AuditLog;
using AuthService.IntegrationTests.Infrastructure;
using PlatformAuth;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>Согласие на обработку данных: настройки проекта (только админ проекта), запись в карточке, подписи в журнале входов.</summary>
public sealed class ConsentSettingsTests : IClassFixture<AuthServiceWebFactory>
{
    private const string SETTINGS = "/auth/admin/consent-settings";
    private const string DOC = "https://example.com/privacy";

    private readonly AuthServiceWebFactory _factory;

    public ConsentSettingsTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        factory.Consent.Reset();
        factory.AuditLog.Reset();
        factory.IdentityAdmin.Reset();
        factory.IdentityAdmin.Add(TestUser.Customer, []);
        factory.IdentityAdmin.Add(TestUser.AdminInAdminMode, [AuthModes.ADMIN]);
    }

    [Fact]
    public async Task Get_DefaultsAndCurrent()
    {
        JsonElement empty = await ResultAsync(await SendAsync(HttpMethod.Get, SETTINGS));
        Assert.False(empty.GetProperty("enabled").GetBoolean());

        _factory.Consent.Current = new ProjectConsentSettings(true, "2", DOC, "Согласен");
        JsonElement settings = await ResultAsync(await SendAsync(HttpMethod.Get, SETTINGS));

        Assert.Equal("2", settings.GetProperty("version").GetString());
        Assert.Equal(DOC, settings.GetProperty("url").GetString());
        Assert.Equal("Согласен", settings.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Set_Saved_Audited_WithoutDocumentText()
    {
        JsonElement settings = await ResultAsync(await SendAsync(
            HttpMethod.Put, SETTINGS, new { enabled = true, version = "1", url = DOC, text = "Секретный текст документа" }));

        Assert.True(settings.GetProperty("enabled").GetBoolean());
        Assert.Equal(new ProjectConsentSettings(true, "1", DOC, "Секретный текст документа"), _factory.Consent.Current);
        AuditEntry entry = Assert.Single(_factory.AuditLog.Entries);
        Assert.Equal((AuditActions.PROJECT_CONSENT_CHANGED, AuditActions.PROJECT_OBJECT), (entry.Action, entry.ObjectType));
        Assert.DoesNotContain("Секретный", entry.Changes, StringComparison.Ordinal);
        Assert.DoesNotContain("example.com", entry.Changes, StringComparison.Ordinal);
        using JsonDocument changes = JsonDocument.Parse(entry.Changes);
        Assert.True(changes.RootElement.GetProperty("enabled").GetProperty("new").GetBoolean());
        Assert.Equal("1", changes.RootElement.GetProperty("version").GetProperty("new").GetString());
    }

    [Fact]
    public async Task Set_Unchanged_NotSaved_NotAudited()
    {
        _factory.Consent.Current = new ProjectConsentSettings(true, "1", DOC, null);

        await ResultAsync(await SendAsync(HttpMethod.Put, SETTINGS, new { enabled = true, version = "1", url = DOC }));

        Assert.Equal(0, _factory.Consent.Saves);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task Set_Disabled_WithoutVersionAndUrl_Saved()
    {
        await ResultAsync(await SendAsync(HttpMethod.Put, SETTINGS, new { enabled = false }));

        Assert.Equal(new ProjectConsentSettings(false, string.Empty, string.Empty, null), _factory.Consent.Current);
    }

    public static TheoryData<string, string, string> Invalid => new()
    {
        { "enabled", """{ "version": "1", "url": "https://example.com/p" }""", "value.is.required" },
        { "version", """{ "enabled": true, "version": "", "url": "https://example.com/p" }""", "value.is.required" },
        { "version", """{ "enabled": true, "version": "%LONG%", "url": "https://example.com/p" }""", "length.is.invalid" },
        { "url", """{ "enabled": true, "version": "1" }""", "value.is.required" },
        { "url", """{ "enabled": true, "version": "1", "url": "http://example.com/p" }""", "invalid.format" },
        { "url", """{ "enabled": false, "version": "1", "url": "javascript:alert(1)" }""", "invalid.format" },
        { "text", """{ "enabled": true, "version": "1", "url": "https://example.com/p", "text": "%TEXT%" }""", "length.is.invalid" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task Set_Invalid_BadRequest_NothingSaved(string field, string body, string code)
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.AdminInAdminMode);
        using var content = new StringContent(
            body.Replace("%LONG%", new string('v', 65), StringComparison.Ordinal).Replace("%TEXT%", new string('t', 2001), StringComparison.Ordinal),
            System.Text.Encoding.UTF8,
            "application/json");

        HttpResponseMessage response = await client.PutAsync(new Uri(SETTINGS, UriKind.Relative), content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument error = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement message = error.RootElement.GetProperty("error").GetProperty("messages")[0];
        Assert.Equal(code, message.GetProperty("code").GetString());
        Assert.Equal(field, message.GetProperty("invalidField").GetString());
        Assert.Equal(0, _factory.Consent.Saves);
    }

    [Fact]
    public async Task Set_KeycloakRefused_Error_NotAudited()
    {
        _factory.Consent.Failure = ProjectConsentErrors.NotPermitted();

        HttpResponseMessage response = await SendAsync(HttpMethod.Put, SETTINGS, new { enabled = false });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("consent.not_permitted", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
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

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, SETTINGS, caller: caller)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Put, SETTINGS, new { enabled = false }, caller)).StatusCode);
        Assert.Equal(0, _factory.Consent.Saves);
    }

    [Fact]
    public async Task Anonymous_Unauthorized()
    {
        using HttpClient client = _factory.CreateClientFor(null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri(SETTINGS, UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task UserCard_ShowsConsent_AndOutdatedWhenVersionDiffers()
    {
        var at = new DateTimeOffset(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);
        _factory.IdentityAdmin.SetConsent(TestUser.Customer, "1", at, "phone-code");
        _factory.Consent.Current = new ProjectConsentSettings(true, "1", DOC, null);

        JsonElement fresh = (await CardAsync()).GetProperty("consent");
        Assert.Equal("1", fresh.GetProperty("version").GetString());
        Assert.Equal(at, fresh.GetProperty("at").GetDateTimeOffset());
        Assert.Equal("phone-code", fresh.GetProperty("channel").GetString());
        Assert.False(fresh.GetProperty("outdated").GetBoolean());

        _factory.Consent.Current = new ProjectConsentSettings(true, "2", DOC, null);
        Assert.True((await CardAsync()).GetProperty("consent").GetProperty("outdated").GetBoolean());

        _factory.Consent.Current = new ProjectConsentSettings(false, "2", DOC, null);
        Assert.False((await CardAsync()).GetProperty("consent").GetProperty("outdated").GetBoolean());
    }

    [Fact]
    public async Task UserCard_NoConsent_Null_AndOpensWhenPluginUnavailable()
    {
        Assert.Equal(JsonValueKind.Null, (await CardAsync()).GetProperty("consent").ValueKind);

        _factory.IdentityAdmin.SetConsent(TestUser.Customer, "1", DateTimeOffset.UtcNow, "password");
        _factory.Consent.Failure = ProjectConsentErrors.NotInstalled();
        JsonElement consent = (await CardAsync()).GetProperty("consent");

        Assert.Equal("1", consent.GetProperty("version").GetString());
        Assert.False(consent.GetProperty("outdated").GetBoolean());
    }

    [Fact]
    public async Task LoginEvents_ConsentEventsLabelled_OtherCustomActionsNeutral()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        _factory.IdentityAdmin.LoginEvents.Clear();
        _factory.IdentityAdmin.LoginEvents.Add(ActionEvent(now, "platform-consent", ("consent_version", "3"), ("consent_channel", "password")));
        _factory.IdentityAdmin.LoginEvents.Add(
            ActionEvent(now.AddMinutes(-1), "platform-consent", ("consent_declined", "true")) with { Type = LoginEventTypes.CUSTOM_REQUIRED_ACTION_ERROR, Error = "rejected_by_user" });
        _factory.IdentityAdmin.LoginEvents.Add(ActionEvent(now.AddMinutes(-2), "platform-update-phone"));
        _factory.IdentityAdmin.LoginEvents.Add(
            new LoginEvent(now.AddMinutes(-3), LoginEventTypes.LOGIN, TestUser.Customer.Id, "10.0.0.1", "sandbox-bff", null, "79990000001"));

        JsonElement events = await ResultAsync(await SendAsync(HttpMethod.Get, $"/auth/admin/login-events?userId={TestUser.Customer.Id}"));

        JsonElement[] items = [.. events.GetProperty("items").EnumerateArray()];
        Assert.Equal(4, items.Length);
        Assert.Equal("Согласие на обработку данных (версия 3)", items[0].GetProperty("description").GetString());
        Assert.Equal("Отказ от согласия", items[1].GetProperty("description").GetString());
        Assert.Equal("Действие при входе", items[2].GetProperty("description").GetString());
        Assert.Equal("LOGIN", items[3].GetProperty("type").GetString());
        Assert.Equal(JsonValueKind.Null, items[3].GetProperty("description").ValueKind);
    }

    private static LoginEvent ActionEvent(DateTimeOffset time, string action, params (string Key, string Value)[] details) =>
        new(
            time,
            LoginEventTypes.CUSTOM_REQUIRED_ACTION,
            TestUser.Customer.Id,
            "10.0.0.1",
            "sandbox-bff",
            null,
            "79990000001",
            Details: new Dictionary<string, string>(details.Select(d => new KeyValuePair<string, string>(d.Key, d.Value)))
            {
                ["custom_required_action"] = action,
            });

    private async Task<JsonElement> CardAsync() =>
        await ResultAsync(await SendAsync(HttpMethod.Get, $"/auth/admin/users/{TestUser.Customer.Id}"));

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, TestUser? caller = null)
    {
        using HttpClient client = _factory.CreateClientFor(caller ?? TestUser.AdminInAdminMode);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ResultAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("result").Clone();
    }
}
