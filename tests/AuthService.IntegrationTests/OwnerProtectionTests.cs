using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.IntegrationTests.Infrastructure;
using PlatformAuth;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// 16.1.1, шаг 3 (ADR 0035): защищённый владелец проекта. Другой админ (с теми же правами) не может через сервис заблокировать его, закрыть доступ, завершить
/// сессии, сбросить пароль, второй фактор и способы входа, отвязать внешний вход, снять роль админа проекта; видеть владельца и улучшать его доступ
/// (разблокировать, открыть доступ, выдать роль) можно. Сам владелец работает с другими как обычный админ, а над собой — по прежним правилам. Владелец не удаляет
/// себя запросом (15.3). Без метки защиты все правила прежние.
/// </summary>
public sealed class OwnerProtectionTests : IClassFixture<AuthServiceWebFactory>
{
    private const string OWNER_PROTECTED = "users.owner_protected";

    private static readonly TestUser s_owner = new("владелец", Guid.NewGuid(), "+79990000901", [AuthModes.CUSTOMER, AuthModes.ADMIN], AuthModes.ADMIN);
    private static readonly TestUser s_other = new("другой админ", Guid.NewGuid(), "+79990000902", [AuthModes.CUSTOMER, AuthModes.ADMIN], AuthModes.ADMIN);
    private static readonly TestUser s_unprotected = new("обычный админ", Guid.NewGuid(), "+79990000903", [AuthModes.CUSTOMER, AuthModes.ADMIN], AuthModes.ADMIN);

    private readonly AuthServiceWebFactory _factory;
    private readonly FakeIdentityAdmin _keycloak;

    public OwnerProtectionTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        _keycloak = factory.IdentityAdmin;
        _keycloak.Reset();
        factory.Revocations.Reset();
        factory.AuditLog.Reset();
        factory.AccountDeletions.Reset();
        _keycloak.Add(s_owner, [AuthModes.ADMIN], email: "owner@example.com", emailVerified: true, ownerProtected: true);
        _keycloak.Add(s_other, [AuthModes.ADMIN]);
        _keycloak.Add(s_unprotected, [AuthModes.ADMIN]);
        _keycloak.Add(TestUser.Customer, []);
    }

    [Fact]
    public async Task OtherAdmin_CannotWorsenTheOwnersAccess_AnyWay()
    {
        (string Name, HttpResponseMessage Response)[] attempts =
        [
            ("блокировка", await SendAsync(s_other, HttpMethod.Put, $"restriction", new { restricted = true, reason = "x" })),
            ("закрыть доступ", await SendAsync(s_other, HttpMethod.Put, "apps/sandbox-bff/access", new { hasAccess = false })),
            ("выйти везде", await SendAsync(s_other, HttpMethod.Post, "logout")),
            ("сброс пароля", await SendAsync(s_other, HttpMethod.Post, "password-reset")),
            ("убрать 2FA", await SendAsync(s_other, HttpMethod.Delete, "two-factor")),
            ("способы входа по умолчанию", await SendAsync(s_other, HttpMethod.Post, "sign-in-methods/reset")),
            ("отвязать Яндекс", await SendAsync(s_other, HttpMethod.Delete, "external-logins/yandex")),
        ];

        foreach ((string name, HttpResponseMessage response) in attempts)
        {
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{name}: ожидали 403, получили {(int)response.StatusCode}");
            Assert.True(await ErrorCodeAsync(response) == OWNER_PROTECTED, $"{name}: ожидали код {OWNER_PROTECTED}");
        }

        Assert.Empty(_keycloak.Logouts);
        Assert.Empty(_keycloak.AttributeChanges);
        Assert.Empty(_keycloak.RoleChanges);
    }

    [Fact]
    public async Task OtherAdmin_CannotRemoveTheOwnersAdminRole_ByRolesOrByRoleEndpoint()
    {
        HttpResponseMessage byRoles = await SendAsync(s_other, HttpMethod.Put, $"/auth/admin/apps/sandbox-api/users/{s_owner.Id}/roles", new { roles = Array.Empty<string>() }, absolute: true);
        HttpResponseMessage byRole = await SendAsync(s_other, HttpMethod.Put, "role", new { role = "customer" });

        Assert.Equal(HttpStatusCode.Forbidden, byRoles.StatusCode);
        Assert.Equal(OWNER_PROTECTED, await ErrorCodeAsync(byRoles));
        Assert.Equal(HttpStatusCode.Forbidden, byRole.StatusCode);
        Assert.Equal(OWNER_PROTECTED, await ErrorCodeAsync(byRole));
        Assert.Empty(_keycloak.RoleChanges);
    }

    [Fact]
    public async Task OtherAdmin_CannotChangeTheOwnersPhone_StaffRuleStillApplies()
    {
        HttpResponseMessage response = await SendAsync(s_other, HttpMethod.Put, "phone", new { phone = "+79990001234" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode); // номер сотрудника за него не меняется (16.2): владелец — сотрудник
        Assert.Empty(_keycloak.AttributeChanges);
    }

    [Fact]
    public async Task OtherAdmin_CanSeeTheOwner_AndImproveTheAccess()
    {
        HttpResponseMessage card = await SendAsync(s_other, HttpMethod.Get, string.Empty);
        Assert.Equal(HttpStatusCode.OK, card.StatusCode);
        using (JsonDocument body = JsonDocument.Parse(await card.Content.ReadAsStringAsync()))
        {
            Assert.True(body.RootElement.GetProperty("result").GetProperty("ownerProtected").GetBoolean()); // в карточке есть метка: админка покажет значок
        }

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(s_other, HttpMethod.Get, "sessions")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(s_other, HttpMethod.Get, "sign-in-methods")).StatusCode);
        // Открыть доступ (улучшение) можно: владелец сам себе его не откроет.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(s_other, HttpMethod.Put, "apps/sandbox-bff/access", new { hasAccess = true })).StatusCode);
    }

    [Fact]
    public async Task OtherAdmin_CanUnblockAnOwnerBlockedByAScript()
    {
        _keycloak.Add(s_owner, [AuthModes.ADMIN], enabled: false, ownerProtected: true);

        HttpResponseMessage response = await SendAsync(s_other, HttpMethod.Put, "restriction", new { restricted = false });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task OtherAdmin_CanGiveTheOwnerAnExtraRole_ButNotTakeAnyAway()
    {
        HttpResponseMessage grant = await SendAsync(s_other, HttpMethod.Put, $"/auth/admin/apps/sandbox-api/users/{s_owner.Id}/roles", new { roles = new[] { AuthModes.ADMIN, AuthModes.MANAGER } }, absolute: true);

        Assert.Equal(HttpStatusCode.OK, grant.StatusCode);
    }

    [Fact]
    public async Task Owner_WorksWithOthersAsARegularAdmin()
    {
        HttpResponseMessage customer = await SendAsync(s_owner, HttpMethod.Put, $"/auth/admin/users/{TestUser.Customer.Id}/restriction", new { restricted = true, reason = "x" }, absolute: true);
        HttpResponseMessage admin = await SendAsync(s_owner, HttpMethod.Put, $"/auth/admin/users/{s_other.Id}/restriction", new { restricted = true, reason = "x" }, absolute: true);

        Assert.Equal(HttpStatusCode.OK, customer.StatusCode);
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode); // защищён только владелец, не любой админ
    }

    [Fact]
    public async Task Owner_OverHimself_KeepsTheOldRules()
    {
        HttpResponseMessage block = await SendAsync(s_owner, HttpMethod.Put, "restriction", new { restricted = true });

        Assert.Equal(HttpStatusCode.Forbidden, block.StatusCode);
        Assert.Equal("users.self_restriction", await ErrorCodeAsync(block));
    }

    [Fact]
    public async Task WithoutTheMark_AdminsCanStillBlockEachOther()
    {
        HttpResponseMessage response = await SendAsync(s_other, HttpMethod.Put, $"/auth/admin/users/{s_unprotected.Id}/restriction", new { restricted = true, reason = "x" }, absolute: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task OwnerDoesNotDeleteHimself_ByARequest()
    {
        using HttpClient client = _factory.CreateClientFor(s_owner, DateTimeOffset.UtcNow);

        HttpResponseMessage response = await client.PostAsJsonAsync(new Uri("/me/account-deletion", UriKind.Relative), new { confirmed = true });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("account_deletion.owner_protected", await ErrorCodeAsync(response));
        Assert.Empty(_factory.AccountDeletions.Items);
    }

    [Fact]
    public async Task AnUnprotectedAdminWithAnotherAdminCanRequestDeletion()
    {
        using HttpClient client = _factory.CreateClientFor(s_unprotected, DateTimeOffset.UtcNow);

        HttpResponseMessage response = await client.PostAsJsonAsync(new Uri("/me/account-deletion", UriKind.Relative), new { confirmed = true });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Запрос админа к владельцу: путь после /auth/admin/users/{id}/ (или полный, если absolute).</summary>
    private async Task<HttpResponseMessage> SendAsync(TestUser caller, HttpMethod method, string path, object? body = null, bool absolute = false)
    {
        using HttpClient client = _factory.CreateClientFor(caller, DateTimeOffset.UtcNow);
        string url = absolute ? path : $"/auth/admin/users/{s_owner.Id}{(path.Length == 0 ? string.Empty : "/" + path)}";
        using HttpRequestMessage request = new(method, new Uri(url, UriKind.Relative));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("error").GetProperty("messages")[0].GetProperty("code").GetString();
    }
}
