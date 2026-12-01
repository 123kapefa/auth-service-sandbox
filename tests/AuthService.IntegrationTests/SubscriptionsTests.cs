using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Core.Features.Events;
using AuthService.Domain.AuditLog;
using AuthService.IntegrationTests.Infrastructure;
using PlatformAuth;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>14.2: подписки сервисов на события — /auth/admin/subscriptions (право services.manage, только человек), ключ подписи показывается один раз.</summary>
public sealed class SubscriptionsTests : IClassFixture<AuthServiceWebFactory>
{
    private static readonly TestUser s_manager =
        new("менеджер", TestUser.ManagerInManagerMode.Id, "+70987654321", [AuthModes.CUSTOMER, AuthModes.MANAGER], AuthModes.MANAGER);

    private readonly AuthServiceWebFactory _factory;

    public SubscriptionsTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        factory.Subscriptions.Reset();
        factory.AuditLog.Reset();
    }

    [Fact]
    public async Task Create_ReturnsSecretOnce_ListHasNone_SecretIsStoredProtected_Audited()
    {
        JsonElement issued = await ResultAsync(await CreateAsync("Профили", "https://hooks.example.test/events", ["user.blocked", "user.created"]));

        string secret = issued.GetProperty("secret").GetString()!;
        Assert.StartsWith("whsec_", secret, StringComparison.Ordinal);
        JsonElement subscription = issued.GetProperty("subscription");
        Assert.Equal(1, subscription.GetProperty("secretVersion").GetInt32());
        Assert.True(subscription.GetProperty("enabled").GetBoolean());
        Assert.Equal(["user.blocked", "user.created"], Strings(subscription, "eventTypes"));

        JsonElement list = await ResultAsync(await SendAsync(HttpMethod.Get, "/auth/admin/subscriptions"));
        Assert.DoesNotContain(secret, list.GetRawText(), StringComparison.Ordinal);
        Assert.False(Assert.Single(list.EnumerateArray()).TryGetProperty("secret", out _));
        Assert.NotEqual(secret, Assert.Single(_factory.Subscriptions.All).ProtectedSecret); // в базе — зашифрованное

        AuditEntry entry = Assert.Single(_factory.AuditLog.Entries);
        Assert.Equal(AuditActions.SUBSCRIPTION_CREATED, entry.Action);
        Assert.DoesNotContain(secret, entry.Changes, StringComparison.Ordinal);
        Assert.DoesNotContain("/events", entry.Changes, StringComparison.Ordinal); // в журнале хост, а не весь адрес (путь и параметры могут нести токен)
        Assert.Contains("hooks.example.test", entry.Changes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EventTypes_ListsEverythingYouCanSubscribeTo()
    {
        JsonElement types = await ResultAsync(await SendAsync(HttpMethod.Get, "/auth/admin/subscriptions/event-types"));

        Assert.Equal(
            [.. EventTypes.Catalog.Keys.Order()],
            [.. types.EnumerateArray().Select(type => type.GetProperty("type").GetString()!).Order()]);
    }

    [Theory]
    [InlineData("http://hooks.example.test/e")] // не https
    [InlineData("https://user:pass@hooks.example.test/e")] // пароль в адресе
    [InlineData("https://127.0.0.1/e")] // loopback
    [InlineData("https://10.0.0.5/e")] // внутренняя сеть
    [InlineData("https://169.254.169.254/latest/meta-data")] // метаданные облака
    [InlineData("https://[::1]/e")]
    [InlineData("ftp://hooks.example.test/e")]
    [InlineData("не адрес")]
    public async Task Create_ForbiddenAddress_BadRequest_NothingSaved(string url)
    {
        HttpResponseMessage response = await CreateAsync("Профили", url, []);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_factory.Subscriptions.All);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Theory]
    [InlineData("", "https://hooks.example.test/e")]
    [InlineData("Профили", "")]
    public async Task Create_EmptyNameOrUrl_BadRequest(string name, string url)
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await CreateAsync(name, url, [])).StatusCode);
    }

    [Fact]
    public async Task Create_UnknownEventType_BadRequest()
    {
        HttpResponseMessage response = await CreateAsync("Профили", "https://hooks.example.test/e", ["user.exploded"]);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_factory.Subscriptions.All);
    }

    [Fact]
    public async Task Update_ChangesSettings_KeepsSecret_Audited()
    {
        JsonElement issued = await ResultAsync(await CreateAsync("Профили", "https://hooks.example.test/events", []));
        string id = issued.GetProperty("subscription").GetProperty("id").GetString()!;
        string protectedSecret = Assert.Single(_factory.Subscriptions.All).ProtectedSecret;

        JsonElement updated = await ResultAsync(await SendAsync(
            HttpMethod.Put,
            $"/auth/admin/subscriptions/{id}",
            new { name = "Профили v2", url = "https://hooks.example.test/v2", eventTypes = new[] { "user.deleted" }, app = "sandbox-bff", enabled = false }));

        Assert.Equal("Профили v2", updated.GetProperty("name").GetString());
        Assert.False(updated.GetProperty("enabled").GetBoolean());
        Assert.Equal("sandbox-bff", updated.GetProperty("app").GetString());
        Assert.Equal(1, updated.GetProperty("secretVersion").GetInt32());
        Assert.Equal(protectedSecret, Assert.Single(_factory.Subscriptions.All).ProtectedSecret);
        Assert.Equal(AuditActions.SUBSCRIPTION_UPDATED, _factory.AuditLog.Entries[^1].Action);
    }

    [Fact]
    public async Task Update_ToForbiddenAddress_BadRequest_NotChanged()
    {
        JsonElement issued = await ResultAsync(await CreateAsync("Профили", "https://hooks.example.test/events", []));
        string id = issued.GetProperty("subscription").GetProperty("id").GetString()!;

        HttpResponseMessage response = await SendAsync(
            HttpMethod.Put, $"/auth/admin/subscriptions/{id}", new { name = "Профили", url = "https://192.168.1.1/x", eventTypes = Array.Empty<string>(), enabled = true });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("https://hooks.example.test/events", Assert.Single(_factory.Subscriptions.All).Url);
    }

    [Fact]
    public async Task RotateSecret_NewSecretShownOnce_VersionGrows_OldOneIsGone()
    {
        JsonElement issued = await ResultAsync(await CreateAsync("Профили", "https://hooks.example.test/events", []));
        string id = issued.GetProperty("subscription").GetProperty("id").GetString()!;
        string oldProtected = Assert.Single(_factory.Subscriptions.All).ProtectedSecret;

        JsonElement rotated = await ResultAsync(await SendAsync(HttpMethod.Post, $"/auth/admin/subscriptions/{id}/rotate-secret"));

        Assert.NotEqual(issued.GetProperty("secret").GetString(), rotated.GetProperty("secret").GetString());
        Assert.Equal(2, rotated.GetProperty("subscription").GetProperty("secretVersion").GetInt32());
        Assert.NotEqual(oldProtected, Assert.Single(_factory.Subscriptions.All).ProtectedSecret);
        Assert.Equal(AuditActions.SUBSCRIPTION_SECRET_ROTATED, _factory.AuditLog.Entries[^1].Action);
    }

    [Fact]
    public async Task Delete_RemovesSubscription_UnknownIsNotFound()
    {
        JsonElement issued = await ResultAsync(await CreateAsync("Профили", "https://hooks.example.test/events", []));
        string id = issued.GetProperty("subscription").GetProperty("id").GetString()!;

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Delete, $"/auth/admin/subscriptions/{id}")).StatusCode);
        Assert.Empty(_factory.Subscriptions.All);
        Assert.Equal(AuditActions.SUBSCRIPTION_DELETED, _factory.AuditLog.Entries[^1].Action);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Delete, $"/auth/admin/subscriptions/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, $"/auth/admin/subscriptions/{Guid.NewGuid()}/rotate-secret")).StatusCode);
    }

    [Fact]
    public async Task WithoutServicesManage_Forbidden_AnonymousUnauthorized()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/auth/admin/subscriptions", caller: s_manager)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CreateAsync("Профили", "https://hooks.example.test/e", [], caller: TestUser.Customer)).StatusCode);

        using HttpClient anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(new Uri("/auth/admin/subscriptions", UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task ServiceToken_CannotManageSubscriptions()
    {
        // Защита в глубину: даже если сервису вручную дали services.manage, подписками он не управляет (как и ключами).
        string token = _factory.CreateServiceToken("service-orders", Guid.NewGuid(), "services.manage");
        using HttpClient client = _factory.CreateClientWithToken(token);

        HttpResponseMessage response = await client.GetAsync(new Uri("/auth/admin/subscriptions", UriKind.Relative));

        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized });
    }

    private static string[] Strings(JsonElement element, string property) =>
        [.. element.GetProperty(property).EnumerateArray().Select(item => item.GetString()!)];

    private async Task<HttpResponseMessage> CreateAsync(string name, string url, string[] eventTypes, TestUser? caller = null)
    {
        using HttpClient client = _factory.CreateClientFor(caller ?? TestUser.AdminInAdminMode);
        return await client.PostAsJsonAsync(new Uri("/auth/admin/subscriptions", UriKind.Relative), new { name, url, eventTypes });
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, TestUser? caller = null)
    {
        using HttpClient client = _factory.CreateClientFor(caller ?? TestUser.AdminInAdminMode);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ResultAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("result").Clone();
    }
}
