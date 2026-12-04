using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Core.Abstractions;
using AuthService.Domain.AuditLog;
using AuthService.IntegrationTests.Infrastructure;
using PlatformAuth;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>Второй фактор для ролей с правами управления: настройка проекта (только админ проекта), запись в журнале, пометка «обязателен по роли» в карточке.</summary>
public sealed class SecondFactorSettingsTests : IClassFixture<AuthServiceWebFactory>
{
    private const string SETTINGS = "/auth/admin/second-factor-settings";

    private readonly AuthServiceWebFactory _factory;

    public SecondFactorSettingsTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        factory.SecondFactor.Reset();
        factory.AuditLog.Reset();
        factory.IdentityAdmin.Reset();
        factory.IdentityAdmin.Add(TestUser.Customer, []);
        factory.IdentityAdmin.Add(TestUser.AdminInAdminMode, [AuthModes.ADMIN]);
        factory.IdentityAdmin.AddCredential(
            TestUser.AdminInAdminMode, new UserCredential("totp-1", Credentials.OTP, "Приложение", DateTimeOffset.UnixEpoch)); // у вызывающего свой фактор
    }

    [Fact]
    public async Task Get_DefaultOff_ThenCurrent()
    {
        Assert.False((await ResultAsync(await SendAsync(HttpMethod.Get, SETTINGS))).GetProperty("enabled").GetBoolean());

        _factory.SecondFactor.Current = new AdminSecondFactorSettings(true);

        Assert.True((await ResultAsync(await SendAsync(HttpMethod.Get, SETTINGS))).GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Set_Saved_Audited()
    {
        JsonElement settings = await ResultAsync(await SendAsync(HttpMethod.Put, SETTINGS, new { enabled = true }));

        Assert.True(settings.GetProperty("enabled").GetBoolean());
        Assert.Equal(new AdminSecondFactorSettings(true), _factory.SecondFactor.Current);
        AuditEntry entry = Assert.Single(_factory.AuditLog.Entries);
        Assert.Equal((AuditActions.PROJECT_SECOND_FACTOR_CHANGED, AuditActions.PROJECT_OBJECT), (entry.Action, entry.ObjectType));
        using JsonDocument changes = JsonDocument.Parse(entry.Changes);
        JsonElement enabled = changes.RootElement.GetProperty("enabled");
        Assert.False(enabled.GetProperty("old").GetBoolean());
        Assert.True(enabled.GetProperty("new").GetBoolean());
    }

    [Fact]
    public async Task Set_Unchanged_NotSaved_NotAudited()
    {
        _factory.SecondFactor.Current = new AdminSecondFactorSettings(true);

        await ResultAsync(await SendAsync(HttpMethod.Put, SETTINGS, new { enabled = true }));

        Assert.Equal(0, _factory.SecondFactor.Saves);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task Set_Off_SavedAndAudited()
    {
        _factory.SecondFactor.Current = new AdminSecondFactorSettings(true);

        await ResultAsync(await SendAsync(HttpMethod.Put, SETTINGS, new { enabled = false }));

        Assert.False(_factory.SecondFactor.Current.Enabled);
        Assert.Single(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task Set_OldLogin_ReauthenticationRequired_BothWays_NothingSaved()
    {
        DateTimeOffset longAgo = DateTimeOffset.UtcNow.AddMinutes(-10);

        foreach (bool enabled in new[] { true, false })
        {
            _factory.SecondFactor.Current = new AdminSecondFactorSettings(!enabled);
            using HttpClient client = _factory.CreateClientFor(TestUser.AdminInAdminMode, longAgo);

            HttpResponseMessage response = await client.PutAsJsonAsync(new Uri(SETTINGS, UriKind.Relative), new { enabled });

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Contains("auth.reauthentication_required", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        Assert.Equal(0, _factory.SecondFactor.Saves);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task Enable_CallerWithoutSecondFactor_CallerUnprotected_NothingSaved()
    {
        _factory.IdentityAdmin.Reset();
        _factory.IdentityAdmin.Add(TestUser.AdminInAdminMode, [AuthModes.ADMIN]); // ни приложения, ни ключа

        HttpResponseMessage response = await SendAsync(HttpMethod.Put, SETTINGS, new { enabled = true });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("second_factor.caller_unprotected", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0, _factory.SecondFactor.Saves);
        Assert.False(_factory.SecondFactor.Current.Enabled);
    }

    [Fact]
    public async Task Enable_CallerWithOnlyRecoveryCodes_CallerUnprotected()
    {
        _factory.IdentityAdmin.Reset();
        _factory.IdentityAdmin.Add(TestUser.AdminInAdminMode, [AuthModes.ADMIN]);
        _factory.IdentityAdmin.AddCredential(
            TestUser.AdminInAdminMode, new UserCredential("rc-1", Credentials.RECOVERY_CODES, null, DateTimeOffset.UnixEpoch));

        HttpResponseMessage response = await SendAsync(HttpMethod.Put, SETTINGS, new { enabled = true });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("second_factor.caller_unprotected", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Enable_CallerWithPasskey_Saved()
    {
        _factory.IdentityAdmin.Reset();
        _factory.IdentityAdmin.Add(TestUser.AdminInAdminMode, [AuthModes.ADMIN]);
        _factory.IdentityAdmin.AddCredential(
            TestUser.AdminInAdminMode, new UserCredential("key-1", Credentials.PASSKEY, "Ключ", DateTimeOffset.UnixEpoch));

        Assert.True((await ResultAsync(await SendAsync(HttpMethod.Put, SETTINGS, new { enabled = true }))).GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Disable_CallerWithoutSecondFactor_Allowed()
    {
        _factory.IdentityAdmin.Reset();
        _factory.IdentityAdmin.Add(TestUser.AdminInAdminMode, [AuthModes.ADMIN]);
        _factory.SecondFactor.Current = new AdminSecondFactorSettings(true);

        Assert.False((await ResultAsync(await SendAsync(HttpMethod.Put, SETTINGS, new { enabled = false }))).GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Set_WithoutEnabled_BadRequest_NothingSaved()
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.AdminInAdminMode);
        using var content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");

        HttpResponseMessage response = await client.PutAsync(new Uri(SETTINGS, UriKind.Relative), content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument error = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement message = error.RootElement.GetProperty("error").GetProperty("messages")[0];
        Assert.Equal(("value.is.required", "enabled"), (message.GetProperty("code").GetString(), message.GetProperty("invalidField").GetString()));
        Assert.Equal(0, _factory.SecondFactor.Saves);
    }

    [Fact]
    public async Task Set_KeycloakRefused_Error_NotAudited()
    {
        _factory.SecondFactor.Failure = AdminSecondFactorErrors.NotPermitted();

        HttpResponseMessage response = await SendAsync(HttpMethod.Put, SETTINGS, new { enabled = true });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("second_factor_settings.not_permitted", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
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
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Put, SETTINGS, new { enabled = true }, caller)).StatusCode);
        Assert.Equal(0, _factory.SecondFactor.Saves);
    }

    [Fact]
    public async Task Anonymous_Unauthorized()
    {
        using HttpClient client = _factory.CreateClientFor(null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri(SETTINGS, UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task UserCard_RequiredByRole_OnlyWhenEnabled_AndOnlyForPrivilegedRoles()
    {
        // Выключено: никому не обязателен.
        Assert.False(await RequiredAsync(TestUser.AdminInAdminMode));

        _factory.SecondFactor.Current = new AdminSecondFactorSettings(true);

        Assert.True(await RequiredAsync(TestUser.AdminInAdminMode));
        Assert.False(await RequiredAsync(TestUser.Customer)); // покупатель — без привилегированных прав
    }

    [Fact]
    public async Task UserCard_PluginUnavailable_OpensWithoutMark()
    {
        _factory.SecondFactor.Current = new AdminSecondFactorSettings(true);
        _factory.SecondFactor.Failure = AdminSecondFactorErrors.NotInstalled();

        Assert.False(await RequiredAsync(TestUser.AdminInAdminMode));
    }

    private async Task<bool> RequiredAsync(TestUser user) =>
        (await ResultAsync(await SendAsync(HttpMethod.Get, $"/auth/admin/users/{user.Id}"))).GetProperty("secondFactorRequired").GetBoolean();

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
