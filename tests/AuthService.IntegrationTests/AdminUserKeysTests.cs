using System.Net;
using System.Text.Json;
using AuthService.Core.Abstractions;
using AuthService.IntegrationTests.Infrastructure;
using PlatformAuth;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>Ключи доступа и коды восстановления в карточке пользователя (16.4): подписи и счётчики, без секретов и Id.</summary>
public sealed class AdminUserKeysTests : IClassFixture<AuthServiceWebFactory>
{
    private const string SECRET = "TOP-SECRET-CREDENTIAL-ID";
    private static readonly DateTimeOffset _created = DateTimeOffset.Parse("2026-10-01T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    private readonly AuthServiceWebFactory _factory;

    public AdminUserKeysTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        _factory.IdentityAdmin.Reset();
        _factory.IdentityAdmin.Add(TestUser.Customer, []);
        _factory.IdentityAdmin.Add(TestUser.AdminInAdminMode, [AuthModes.ADMIN]);
        _factory.IdentityAdmin.Add(TestUser.ManagerInManagerMode, [AuthModes.MANAGER]);
    }

    [Fact]
    public async Task Detail_ShowsPasskeyLabelsAndRecoveryCodesLeft()
    {
        Seed();

        JsonElement user = await ResultAsync(TestUser.AdminInAdminMode, TestUser.Customer);

        JsonElement[] keys = [.. user.GetProperty("passkeys").EnumerateArray()];
        Assert.Equal(["MacBook", "iPhone"], keys.Select(key => key.GetProperty("label").GetString()));
        Assert.Equal(_created.AddDays(1), keys[1].GetProperty("createdAt").GetDateTimeOffset());
        JsonElement codes = user.GetProperty("recoveryCodes");
        Assert.Equal((8, 10), (codes.GetProperty("remaining").GetInt32(), codes.GetProperty("total").GetInt32()));
        Assert.Equal(_created.AddDays(2), codes.GetProperty("createdAt").GetDateTimeOffset());
        Assert.True(user.GetProperty("hasTwoFactor").GetBoolean()); // совместимость: старые поля на месте
    }

    [Fact]
    public async Task Detail_NoKeysNoCodes_EmptyListAndNull()
    {
        JsonElement user = await ResultAsync(TestUser.AdminInAdminMode, TestUser.Customer);

        Assert.Empty(user.GetProperty("passkeys").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, user.GetProperty("recoveryCodes").ValueKind);
        Assert.False(user.GetProperty("hasTwoFactor").GetBoolean());
    }

    [Fact]
    public async Task Detail_NoSecretsAndNoCredentialIds()
    {
        Seed();

        using HttpResponseMessage response = await GetAsync(TestUser.AdminInAdminMode, TestUser.Customer);
        string json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(SECRET, json, StringComparison.Ordinal);
        Assert.DoesNotContain("credentialId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("publicKey", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Detail_ManagerSeesCustomer_NoPermission_Forbidden_Staff_Forbidden()
    {
        Seed();

        using HttpResponseMessage manager = await GetAsync(TestUser.ManagerInManagerMode, TestUser.Customer);
        using HttpResponseMessage plain = await GetAsync(TestUser.Customer, TestUser.Customer);
        using HttpResponseMessage staff = await GetAsync(TestUser.ManagerInManagerMode, TestUser.AdminInAdminMode);

        Assert.Equal(HttpStatusCode.OK, manager.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, plain.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, staff.StatusCode);
        Assert.DoesNotContain("MacBook", await staff.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Detail_ForeignUserKeys_NotMixed()
    {
        Seed();
        _factory.IdentityAdmin.AddCredential(TestUser.AdminInAdminMode, new UserCredential("a-1", Credentials.PASSKEY, "Ключ-админа", _created));

        JsonElement user = await ResultAsync(TestUser.AdminInAdminMode, TestUser.Customer);

        Assert.DoesNotContain("Ключ-админа", user.GetRawText(), StringComparison.Ordinal);
    }

    private void Seed()
    {
        TestUser user = TestUser.Customer;
        _factory.IdentityAdmin.AddCredential(user, new UserCredential(SECRET + "-1", Credentials.PASSKEY, "MacBook", _created));
        _factory.IdentityAdmin.AddCredential(user, new UserCredential(SECRET + "-2", Credentials.PASSKEY, "iPhone", _created.AddDays(1)));
        _factory.IdentityAdmin.AddCredential(user, new UserCredential(SECRET + "-3", Credentials.RECOVERY_CODES, null, _created.AddDays(2), 8, 10));
    }

    private async Task<HttpResponseMessage> GetAsync(TestUser caller, TestUser target)
    {
        using HttpClient client = _factory.CreateClientFor(caller);
        return await client.GetAsync(new Uri($"/auth/admin/users/{target.Id}", UriKind.Relative));
    }

    private async Task<JsonElement> ResultAsync(TestUser caller, TestUser target)
    {
        using HttpResponseMessage response = await GetAsync(caller, target);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("result").Clone();
    }
}
