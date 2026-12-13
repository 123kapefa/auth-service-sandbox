using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Core.Features.Admin.Catalog;
using AuthService.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PlatformAuth;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// 19.5, ADR 0039: проект со входом сотрудников (Installation:StaffLogin) выдаёт роли с правами управления только рабочим аккаунтам — привязанным к провайдеру staff;
/// обычному аккаунту — 403 roles.staff_only. Роли без прав управления и обычный проект (без StaffLogin) — как раньше.
/// </summary>
public sealed class StaffOnlyRoleTests : IClassFixture<AuthServiceWebFactory>
{
    private readonly AuthServiceWebFactory _factory;
    private readonly FakeIdentityAdmin _keycloak;

    public StaffOnlyRoleTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        _keycloak = factory.IdentityAdmin;
        _keycloak.Reset();
        factory.Revocations.Reset();
        factory.AuditLog.Reset();
        factory.Services.GetServices<IHostedService>().OfType<PermissionCatalogSync>().Single().SyncOnceAsync(default).GetAwaiter().GetResult();
        _keycloak.AddAppRole("sandbox-api", "support", "users.view", "profile.view");
        _keycloak.AddAppRole("sandbox-api", "auditor", "audit.view", "roles.manage");
        _keycloak.Add(TestUser.Customer, []);
        _keycloak.Add(TestUser.AdminInAdminMode, [AuthModes.ADMIN]);
    }

    [Fact]
    public async Task ManagementRole_ToOrdinaryAccount_Refused()
    {
        HttpResponseMessage response = await GrantAsync("auditor", staffLogin: true);

        await AssertErrorAsync(response, HttpStatusCode.Forbidden, "roles.staff_only");
        Assert.Empty(_keycloak.RoleChanges);
    }

    [Fact]
    public async Task ManagementRole_ToStaffAccount_Allowed()
    {
        _keycloak.Link(TestUser.Customer, "staff");

        HttpResponseMessage response = await GrantAsync("auditor", staffLogin: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotEmpty(_keycloak.RoleChanges);
    }

    [Fact]
    public async Task ManagementRole_ToAccountLinkedOnlyToOtherProvider_Refused()
    {
        _keycloak.Link(TestUser.Customer, "yandex");

        await AssertErrorAsync(await GrantAsync("auditor", staffLogin: true), HttpStatusCode.Forbidden, "roles.staff_only");
    }

    [Fact]
    public async Task OrdinaryRole_ToOrdinaryAccount_Allowed()
    {
        HttpResponseMessage response = await GrantAsync("support", staffLogin: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ManagementRole_InProjectWithoutStaffLogin_AsBefore()
    {
        HttpResponseMessage response = await GrantAsync("auditor", staffLogin: false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // Вход сотрудников (19.7): роли в нём назначаются только на сервере (main-admin.py), ни выдачей роли, ни приглашением.
    [Fact]
    public async Task OnStaffInstance_RolesAreNotGrantedFromTheAdminUi()
    {
        using HttpClient client = StaffClient();

        HttpResponseMessage response = await client.PutAsJsonAsync(
            new Uri($"/auth/admin/apps/sandbox-api/users/{TestUser.Customer.Id}/roles", UriKind.Relative), new { roles = new[] { "support" } });

        await AssertErrorAsync(response, HttpStatusCode.Forbidden, "roles.staff_server_only");
        Assert.Empty(_keycloak.RoleChanges);
    }

    [Fact]
    public async Task OnStaffInstance_InvitationsToRolesAreRefused()
    {
        using HttpClient client = StaffClient();

        HttpResponseMessage response = await client.PostAsJsonAsync(
            new Uri("/auth/admin/apps/sandbox-api/invitations", UriKind.Relative), new { channel = "email", address = "a@example.com", roles = new[] { "support" } });

        await AssertErrorAsync(response, HttpStatusCode.Forbidden, "roles.staff_server_only");
    }

    [Fact]
    public async Task OnStaffInstance_ProjectsAnswerMarksStaff()
    {
        using HttpClient client = StaffClient();

        HttpResponseMessage response = await client.GetAsync(new Uri("/auth/projects", UriKind.Relative));

        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(body.RootElement.GetProperty("result").GetProperty("staff").GetBoolean());
    }

    private HttpClient StaffClient()
    {
        HttpClient client = _factory.WithWebHostBuilder(builder => builder.UseSetting("Installation:Role", "Staff")).CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _factory.CreateToken(TestUser.AdminInAdminMode, DateTimeOffset.UtcNow));
        return client;
    }

    private async Task<HttpResponseMessage> GrantAsync(string role, bool staffLogin)
    {
        using HttpClient client = _factory.WithWebHostBuilder(builder => builder.UseSetting("Installation:StaffLogin", staffLogin ? "true" : "false")).CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _factory.CreateToken(TestUser.AdminInAdminMode, DateTimeOffset.UtcNow));
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri($"/auth/admin/apps/sandbox-api/users/{TestUser.Customer.Id}/roles", UriKind.Relative))
        {
            Content = JsonContent.Create(new { roles = new[] { role } }),
        };
        return await client.SendAsync(request);
    }

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, body.RootElement.GetProperty("error").GetProperty("messages")[0].GetProperty("code").GetString());
    }
}
