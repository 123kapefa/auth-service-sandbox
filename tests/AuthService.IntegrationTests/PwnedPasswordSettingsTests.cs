using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Core.Abstractions;
using AuthService.Domain.AuditLog;
using AuthService.IntegrationTests.Infrastructure;
using PlatformAuth;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>Проверка паролей по базам утечек: настройка проекта (только админ проекта), запись в журнал действий.</summary>
public sealed class PwnedPasswordSettingsTests : IClassFixture<AuthServiceWebFactory>
{
    private const string SETTINGS = "/auth/admin/pwned-password-settings";

    private readonly AuthServiceWebFactory _factory;

    public PwnedPasswordSettingsTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        factory.PwnedPasswords.Reset();
        factory.AuditLog.Reset();
        factory.IdentityAdmin.Reset();
        factory.IdentityAdmin.Add(TestUser.Customer, []);
        factory.IdentityAdmin.Add(TestUser.AdminInAdminMode, [AuthModes.ADMIN]);
    }

    [Fact]
    public async Task Get_EnabledByDefault_AndAvailability()
    {
        JsonElement settings = await ResultAsync(await SendAsync(HttpMethod.Get, SETTINGS));
        Assert.True(settings.GetProperty("enabled").GetBoolean());
        Assert.True(settings.GetProperty("available").GetBoolean());

        _factory.PwnedPasswords.Current = new ProjectPwnedPasswordsSettings(false, false);
        settings = await ResultAsync(await SendAsync(HttpMethod.Get, SETTINGS));
        Assert.False(settings.GetProperty("enabled").GetBoolean());
        Assert.False(settings.GetProperty("available").GetBoolean());
    }

    [Fact]
    public async Task Set_Saved_AndAudited()
    {
        JsonElement settings = await ResultAsync(await SendAsync(HttpMethod.Put, SETTINGS, new { enabled = false }));

        Assert.False(settings.GetProperty("enabled").GetBoolean());
        Assert.False(_factory.PwnedPasswords.Current.Enabled);
        AuditEntry entry = Assert.Single(_factory.AuditLog.Entries);
        Assert.Equal((AuditActions.PROJECT_PWNED_PASSWORDS_CHANGED, AuditActions.PROJECT_OBJECT), (entry.Action, entry.ObjectType));
        using JsonDocument changes = JsonDocument.Parse(entry.Changes);
        JsonElement enabled = changes.RootElement.GetProperty("enabled");
        Assert.True(enabled.GetProperty("old").GetBoolean());
        Assert.False(enabled.GetProperty("new").GetBoolean());
    }

    [Fact]
    public async Task Set_Unchanged_NotSaved_NotAudited()
    {
        await ResultAsync(await SendAsync(HttpMethod.Put, SETTINGS, new { enabled = true }));

        Assert.Equal(0, _factory.PwnedPasswords.Saves);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task Set_WithoutEnabled_BadRequest_NothingSaved()
    {
        HttpResponseMessage response = await SendAsync(HttpMethod.Put, SETTINGS, new { });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument error = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement message = error.RootElement.GetProperty("error").GetProperty("messages")[0];
        Assert.Equal("value.is.required", message.GetProperty("code").GetString());
        Assert.Equal("enabled", message.GetProperty("invalidField").GetString());
        Assert.Equal(0, _factory.PwnedPasswords.Saves);
    }

    [Fact]
    public async Task Set_KeycloakRefused_Error_NotAudited()
    {
        _factory.PwnedPasswords.Failure = ProjectPwnedPasswordsErrors.NotPermitted();

        HttpResponseMessage response = await SendAsync(HttpMethod.Put, SETTINGS, new { enabled = false });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("pwned_passwords.not_permitted", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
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
        Assert.Equal(0, _factory.PwnedPasswords.Saves);
    }

    [Fact]
    public async Task Anonymous_Unauthorized()
    {
        using HttpClient client = _factory.CreateClientFor(null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri(SETTINGS, UriKind.Relative))).StatusCode);
    }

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
