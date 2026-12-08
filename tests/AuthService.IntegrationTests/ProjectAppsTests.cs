using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Core.Abstractions;
using AuthService.Domain.AuditLog;
using AuthService.IntegrationTests.Infrastructure;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>Приложения проекта из админки: список, создание, адреса возврата — только админ проекта; плагин Keycloak подменён.</summary>
public sealed class ProjectAppsTests : IClassFixture<AuthServiceWebFactory>
{
    private const string PATH = "/auth/admin/apps";

    private readonly AuthServiceWebFactory _factory;

    public ProjectAppsTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        factory.ProjectApps.Reset();
        factory.AuditLog.Reset();
    }

    [Fact]
    public async Task List_ReturnsApps()
    {
        _factory.ProjectApps.Apps.Add(new ProjectApp("orders", "Заказы", ["https://orders.example.com"], "employee"));

        JsonElement apps = await ResultAsync(await SendAsync(HttpMethod.Get));

        JsonElement app = Assert.Single(apps.EnumerateArray());
        Assert.Equal("orders", app.GetProperty("code").GetString());
        Assert.Equal("Заказы", app.GetProperty("name").GetString());
        Assert.Equal("https://orders.example.com", app.GetProperty("webUrls")[0].GetString());
        Assert.Equal("employee", app.GetProperty("defaultRole").GetString());
    }

    [Fact]
    public async Task Create_Saved_TrimmedAndDeduplicated_Audited()
    {
        HttpResponseMessage response = await SendAsync(
            HttpMethod.Post, new { code = "orders", name = "  Заказы ", defaultRole = " employee ", webUrls = new[] { " https://orders.example.com ", "https://orders.example.com", "" } });

        JsonElement app = await ResultAsync(response);
        Assert.Equal("Заказы", app.GetProperty("name").GetString());
        ProjectApp saved = _factory.ProjectApps.Apps.Single();
        Assert.Equal(("orders", "Заказы", "employee"), (saved.Code, saved.Name, saved.DefaultRole));
        Assert.Equal(["https://orders.example.com"], saved.WebUrls);
        AuditEntry entry = Assert.Single(_factory.AuditLog.Entries);
        Assert.Equal((AuditActions.PROJECT_APP_CREATED, AuditActions.APP_OBJECT, "orders"), (entry.Action, entry.ObjectType, entry.ObjectName));
        Assert.Contains("https://orders.example.com", entry.Changes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Create_WithoutUrlsAndRole_Saved()
    {
        await ResultAsync(await SendAsync(HttpMethod.Post, new { code = "crm", name = "CRM" }));

        ProjectApp saved = _factory.ProjectApps.Apps.Single();
        Assert.Equal(("crm", "CRM", null), (saved.Code, saved.Name, saved.DefaultRole));
        Assert.Empty(saved.WebUrls);
    }

    [Fact]
    public async Task Create_CodeTaken_Conflict_NotAudited()
    {
        _factory.ProjectApps.Apps.Add(new ProjectApp("orders", "Заказы", [], null));

        HttpResponseMessage response = await SendAsync(HttpMethod.Post, new { code = "orders", name = "Другое" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("projectApps.exists", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    public static TheoryData<string, string, string> Invalid => new()
    {
        { "code", """{ "name": "X" }""", "value.is.required" },
        { "code", """{ "code": "Orders", "name": "X" }""", "invalid.format" },
        { "code", """{ "code": "a", "name": "X" }""", "invalid.format" },
        { "code", """{ "code": "-orders", "name": "X" }""", "invalid.format" },
        { "code", $$"""{ "code": "{{new string('a', 41)}}", "name": "X" }""", "invalid.format" },
        { "name", """{ "code": "orders", "name": "  " }""", "value.is.required" },
        { "name", $$"""{ "code": "orders", "name": "{{new string('x', 101)}}" }""", "length.is.invalid" },
        { "defaultRole", $$"""{ "code": "orders", "name": "X", "defaultRole": "{{new string('r', 64)}}" }""", "length.is.invalid" },
        { "webUrls", """{ "code": "orders", "name": "X", "webUrls": ["https://a.example","https://b.example","https://c.example","https://d.example","https://e.example","https://f.example"] }""", "projectApps.too_many_urls" },
        { "webUrls", $$"""{ "code": "orders", "name": "X", "webUrls": ["https://{{new string('a', 200)}}.example"] }""", "length.is.invalid" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task Create_Invalid_BadRequest_NothingSaved(string field, string body, string code)
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.AdminInAdminMode);
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        HttpResponseMessage response = await client.PostAsync(new Uri(PATH, UriKind.Relative), content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument error = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement message = error.RootElement.GetProperty("error").GetProperty("messages")[0];
        Assert.Equal(code, message.GetProperty("code").GetString());
        Assert.Equal(field, message.GetProperty("invalidField").GetString());
        Assert.Equal(0, _factory.ProjectApps.Writes);
    }

    [Fact]
    public async Task Create_PluginRejected_BadRequest_NotAudited()
    {
        _factory.ProjectApps.Failure = ProjectAppsErrors.Rejected("Такой код зарезервирован.", "code");

        HttpResponseMessage response = await SendAsync(HttpMethod.Post, new { code = "account", name = "X" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("projectApps.invalid", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task Create_KeycloakRefused_Error_NotAudited()
    {
        _factory.ProjectApps.Failure = ProjectAppsErrors.NotPermitted();

        HttpResponseMessage response = await SendAsync(HttpMethod.Post, new { code = "orders", name = "Заказы" });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("projectApps.not_permitted", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task SetWeb_Replaced_Audited_OldAndNew()
    {
        _factory.ProjectApps.Apps.Add(new ProjectApp("orders", "Заказы", ["https://old.example.com"], "employee"));

        JsonElement app = await ResultAsync(await SendAsync(HttpMethod.Put, new { webUrls = new[] { "https://new.example.com" } }, path: $"{PATH}/orders/web"));

        Assert.Equal("https://new.example.com", app.GetProperty("webUrls")[0].GetString());
        Assert.Equal(["https://new.example.com"], _factory.ProjectApps.Apps.Single().WebUrls);
        AuditEntry entry = Assert.Single(_factory.AuditLog.Entries);
        Assert.Equal((AuditActions.PROJECT_APP_WEB_CHANGED, "orders"), (entry.Action, entry.ObjectName));
        using JsonDocument changes = JsonDocument.Parse(entry.Changes);
        JsonElement urls = changes.RootElement.GetProperty("webUrls");
        Assert.Equal("https://old.example.com", urls.GetProperty("old")[0].GetString());
        Assert.Equal("https://new.example.com", urls.GetProperty("new")[0].GetString());
    }

    public static TheoryData<string, string> InvalidWeb => new()
    {
        { """{ "webUrls": [] }""", "value.is.required" },
        { """{ "webUrls": ["  "] }""", "value.is.required" },
        { """{ "webUrls": ["https://a.example","https://b.example","https://c.example","https://d.example","https://e.example","https://f.example"] }""", "projectApps.too_many_urls" },
        { $$"""{ "webUrls": ["https://{{new string('a', 200)}}.example"] }""", "length.is.invalid" },
    };

    [Theory]
    [MemberData(nameof(InvalidWeb))]
    public async Task SetWeb_Invalid_BadRequest_NothingSaved(string body, string code)
    {
        _factory.ProjectApps.Apps.Add(new ProjectApp("orders", "Заказы", ["https://old.example.com"], null));
        using HttpClient client = _factory.CreateClientFor(TestUser.AdminInAdminMode);
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        HttpResponseMessage response = await client.PutAsync(new Uri($"{PATH}/orders/web", UriKind.Relative), content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument error = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, error.RootElement.GetProperty("error").GetProperty("messages")[0].GetProperty("code").GetString());
        Assert.Equal(0, _factory.ProjectApps.Writes);
        Assert.Equal(["https://old.example.com"], _factory.ProjectApps.Apps.Single().WebUrls);
    }

    [Fact]
    public async Task SetWeb_KeycloakUnavailable_Error_NotAudited()
    {
        _factory.ProjectApps.Apps.Add(new ProjectApp("orders", "Заказы", ["https://old.example.com"], null));
        _factory.ProjectApps.Failure = IdentityProviderErrors.Unavailable();

        HttpResponseMessage response = await SendAsync(HttpMethod.Put, new { webUrls = new[] { "https://new.example.com" } }, path: $"{PATH}/orders/web");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task SetWeb_UnknownApp_NotFound()
    {
        HttpResponseMessage response = await SendAsync(HttpMethod.Put, new { webUrls = new[] { "https://a.example.com" } }, path: $"{PATH}/ghost/web");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task SetWeb_NoList_BadRequest()
    {
        _factory.ProjectApps.Apps.Add(new ProjectApp("orders", "Заказы", [], null));

        HttpResponseMessage response = await SendAsync(HttpMethod.Put, new { }, path: $"{PATH}/orders/web");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _factory.ProjectApps.Writes);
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
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, new { code = "orders", name = "X" }, caller)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Put, new { webUrls = new[] { "https://a.example.com" } }, caller, $"{PATH}/orders/web")).StatusCode);
        Assert.Equal(0, _factory.ProjectApps.Writes);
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
