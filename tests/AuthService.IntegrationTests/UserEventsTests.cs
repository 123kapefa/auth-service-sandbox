using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Events;
using AuthService.Domain.AuditLog;
using AuthService.Domain.Events;
using AuthService.IntegrationTests.Infrastructure;
using PlatformAuth;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// 14.2: действия с пользователем (блокировка, роли, доступ к приложению) кладут события в очередь доставки вместе с записью журнала — по одному на каждую
/// подходящую подписку. Подписки и очередь в памяти, Keycloak подменён.
/// </summary>
public sealed class UserEventsTests : IClassFixture<AuthServiceWebFactory>
{
    private static readonly DateTimeOffset s_created = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly AuthServiceWebFactory _factory;
    private readonly FakeIdentityAdmin _keycloak;

    public UserEventsTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        _keycloak = factory.IdentityAdmin;
        _keycloak.Reset();
        factory.Revocations.Reset();
        factory.AuditLog.Reset();
        factory.Subscriptions.Reset();
        _keycloak.Add(TestUser.Customer, []);
        _keycloak.Add(TestUser.AdminInAdminMode, [AuthModes.ADMIN]);
        _keycloak.Add(TestUser.ManagerInManagerMode, [AuthModes.MANAGER]);
    }

    [Fact]
    public async Task Block_QueuesEventForEverySubscription_InOneWriteWithAuditEntry()
    {
        EventSubscription first = Subscribe("Профили");
        EventSubscription second = Subscribe("Заказы");

        HttpResponseMessage response = await PutRestrictionAsync(new { restricted = true, reason = " мошенничество " });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(AuditActions.USER_RESTRICTION_CHANGED, Assert.Single(_factory.AuditLog.Entries).Action);
        Assert.Equal(2, _factory.AuditLog.Events.Count);
        Assert.Equal([.. new[] { first.Id, second.Id }.Order()], [.. _factory.AuditLog.Events.Select(found => Payload(found).GetProperty("subscriptionId").GetGuid()).Order()]);
        OutboxEvent queued = _factory.AuditLog.Events[0];
        Assert.Equal(EventTypes.USER_BLOCKED, queued.Type);
        JsonElement payload = Payload(queued);
        Assert.Equal(TestUser.Customer.Id, payload.GetProperty("userId").GetGuid());
        Assert.Equal("мошенничество", payload.GetProperty("data").GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, payload.GetProperty("app").ValueKind);
        Assert.Contains(queued.Key, new[] { $"{first.Id:N}:{TestUser.Customer.Id:N}", $"{second.Id:N}:{TestUser.Customer.Id:N}" });
    }

    [Fact]
    public async Task Unblock_QueuesUnblockedEvent_AlreadyBlockedQueuesNothing()
    {
        Subscribe("Профили");
        await PutRestrictionAsync(new { restricted = true });
        _factory.AuditLog.Reset();

        await PutRestrictionAsync(new { restricted = true }); // уже заблокирован — тихий успех
        Assert.Empty(_factory.AuditLog.Events);

        await PutRestrictionAsync(new { restricted = false });
        Assert.Equal(EventTypes.USER_UNBLOCKED, Assert.Single(_factory.AuditLog.Events).Type);
    }

    [Fact]
    public async Task NoSubscriptions_ActionWorks_NothingQueued()
    {
        HttpResponseMessage response = await PutRestrictionAsync(new { restricted = true });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Single(_factory.AuditLog.Entries);
        Assert.Empty(_factory.AuditLog.Events);
    }

    [Fact]
    public async Task DisabledSubscription_GetsNothing_AndTypeFilterIsRespected()
    {
        EventSubscription disabled = Subscribe("Выключена");
        disabled.Update("Выключена", disabled.Url, [], null, enabled: false, s_created);
        EventSubscription onlyUnblocked = Subscribe("Только разблокировка", types: [EventTypes.USER_UNBLOCKED]);

        await PutRestrictionAsync(new { restricted = true });
        Assert.Empty(_factory.AuditLog.Events);

        await PutRestrictionAsync(new { restricted = false });
        OutboxEvent queued = Assert.Single(_factory.AuditLog.Events);
        Assert.Equal(onlyUnblocked.Id, Payload(queued).GetProperty("subscriptionId").GetGuid());
    }

    [Fact]
    public async Task SubscriptionsStoreBroken_ActionStillDone_AuditStillWritten_NoEvents()
    {
        Subscribe("Профили");
        _factory.Subscriptions.Broken = true;

        HttpResponseMessage response = await PutRestrictionAsync(new { restricted = true });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // человек заблокирован в любом случае
        Assert.Single(_factory.AuditLog.Entries);
        Assert.Empty(_factory.AuditLog.Events);
        Assert.Equal(TestUser.Customer.Id, Assert.Single(_keycloak.Logouts));
    }

    [Fact]
    public async Task AuditBroken_ActionStillDone_EventsAreNotLeftHalfWritten()
    {
        Subscribe("Профили");
        _factory.AuditLog.Broken = true;

        HttpResponseMessage response = await PutRestrictionAsync(new { restricted = true });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(_factory.AuditLog.Events); // журнал и события — одна запись: нет журнала — нет и событий
    }

    [Fact]
    public async Task RolesChanged_EventCarriesGrantedAndRevoked_ForTheApp()
    {
        EventSubscription subscription = Subscribe("Профили");

        HttpResponseMessage response = await PutRolesAsync(new { roles = new[] { "manager" } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        OutboxEvent queued = Assert.Single(_factory.AuditLog.Events);
        Assert.Equal(EventTypes.USER_ROLES_CHANGED, queued.Type);
        JsonElement payload = Payload(queued);
        Assert.Equal(subscription.Id, payload.GetProperty("subscriptionId").GetGuid());
        Assert.Equal("sandbox-api", payload.GetProperty("app").GetString());
        JsonElement data = payload.GetProperty("data");
        Assert.Equal(["manager"], Strings(data, "granted"));
        Assert.Empty(Strings(data, "revoked"));
        Assert.Contains("manager", Strings(data, "roles"));
    }

    [Fact]
    public async Task AppAccess_ClosedAndOpened_QueueTwoEventTypes_OnlyForSubscriptionsOfThatApp()
    {
        EventSubscription anyApp = Subscribe("Все приложения");
        EventSubscription bffOnly = Subscribe("Только bff", app: "sandbox-bff");
        EventSubscription managerOnly = Subscribe("Только 1С", app: "manager-1c");

        await PutAccessAsync("sandbox-bff", hasAccess: false);
        Assert.Equal(
            [.. new[] { anyApp.Id, bffOnly.Id }.Order()],
            [.. _factory.AuditLog.Events.Select(found => Payload(found).GetProperty("subscriptionId").GetGuid()).Order()]);
        Assert.All(_factory.AuditLog.Events, found => Assert.Equal(EventTypes.USER_APP_ACCESS_REVOKED, found.Type));
        Assert.DoesNotContain(_factory.AuditLog.Events, found => Payload(found).GetProperty("subscriptionId").GetGuid() == managerOnly.Id);

        _factory.AuditLog.Reset();
        await PutAccessAsync("sandbox-bff", hasAccess: true);
        Assert.All(_factory.AuditLog.Events, found => Assert.Equal(EventTypes.USER_APP_ACCESS_GRANTED, found.Type));
        Assert.Equal(2, _factory.AuditLog.Events.Count);
    }

    [Fact]
    public async Task AccountWideEvent_ReachesSubscriptionLimitedToOneApp()
    {
        EventSubscription bffOnly = Subscribe("Только bff", app: "sandbox-bff");

        await PutRestrictionAsync(new { restricted = true });

        Assert.Equal(bffOnly.Id, Payload(Assert.Single(_factory.AuditLog.Events)).GetProperty("subscriptionId").GetGuid());
    }

    private static JsonElement Payload(OutboxEvent queued) => JsonDocument.Parse(queued.PayloadJson).RootElement.Clone();

    private static string[] Strings(JsonElement element, string property) =>
        [.. element.GetProperty(property).EnumerateArray().Select(item => item.GetString()!)];

    private EventSubscription Subscribe(string name, string[]? types = null, string? app = null)
    {
        EventSubscription subscription = EventSubscription.Create(name, "https://hooks.example.test/events", types ?? [], app, "protected", s_created, null);
        _factory.Subscriptions.AddAsync(subscription, CancellationToken.None).GetAwaiter().GetResult();
        return subscription;
    }

    private async Task<HttpResponseMessage> PutRestrictionAsync(object body)
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.AdminInAdminMode);
        return await client.PutAsJsonAsync(new Uri($"/auth/admin/users/{TestUser.Customer.Id}/restriction", UriKind.Relative), body);
    }

    private async Task<HttpResponseMessage> PutRolesAsync(object body)
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.AdminInAdminMode);
        return await client.PutAsJsonAsync(new Uri($"/auth/admin/apps/sandbox-api/users/{TestUser.Customer.Id}/roles", UriKind.Relative), body);
    }

    private async Task<HttpResponseMessage> PutAccessAsync(string clientId, bool hasAccess)
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.AdminInAdminMode);
        return await client.PutAsJsonAsync(new Uri($"/auth/admin/users/{TestUser.Customer.Id}/apps/{clientId}/access", UriKind.Relative), new { hasAccess });
    }
}
