using AuthService.Core.Abstractions;
using AuthService.Domain.Events;
using AuthService.InfrastructureTests.Infrastructure;
using Npgsql;
using Xunit;

namespace AuthService.InfrastructureTests;

/// <summary>
/// 14.2 на настоящем Postgres: подписки (массив типов, итог доставки не затирает настройки) и события Keycloak (отпечаток и очередь — одна транзакция,
/// повтор и параллельный опрос не создают второго события, позиция опроса не откатывается).
/// </summary>
[Collection(InfrastructureCollection.NAME)]
[Trait("Category", TestCategories.INFRASTRUCTURE)]
public sealed class EventsStoreTests(InfrastructureFixture fixture) : PostgresTest(fixture)
{
    [Fact]
    public async Task Subscription_RoundTrips_WithEventTypesArray_AndOnlyEnabledAreListedForFanOut()
    {
        EventSubscription active = EventSubscription.Create("Профили", "https://hooks.example.test/a", ["user.blocked", "user.created"], "sandbox-bff", "secret-a", Now, Guid.CreateVersion7());
        EventSubscription all = EventSubscription.Create("Все", "https://hooks.example.test/b", [], null, "secret-b", Now.AddSeconds(1), null);
        EventSubscription off = EventSubscription.Create("Выключена", "https://hooks.example.test/c", [], null, "secret-c", Now.AddSeconds(2), null);
        off.Update("Выключена", off.Url, [], null, enabled: false, Now);
        foreach (EventSubscription subscription in new[] { active, all, off })
        {
            await InScopeAsync<IEventSubscriptionStore>(store => store.AddAsync(subscription, CancellationToken.None));
        }

        IReadOnlyList<EventSubscription> listed = await InScopeAsync<IEventSubscriptionStore, IReadOnlyList<EventSubscription>>(store => store.ListAsync(CancellationToken.None));
        IReadOnlyList<EventSubscription> enabled = await InScopeAsync<IEventSubscriptionStore, IReadOnlyList<EventSubscription>>(store => store.ListEnabledAsync(CancellationToken.None));

        Assert.Equal(["Профили", "Все", "Выключена"], listed.Select(found => found.Name));
        EventSubscription loaded = listed[0];
        Assert.Equal(["user.blocked", "user.created"], loaded.EventTypes);
        Assert.Equal("sandbox-bff", loaded.App);
        Assert.Equal("secret-a", loaded.ProtectedSecret);
        Assert.Empty(listed[1].EventTypes);
        Assert.Null(listed[1].App);
        Assert.Equal(["Профили", "Все"], enabled.Select(found => found.Name).Order(StringComparer.Ordinal).Reverse());
        Assert.True(loaded.Matches("user.blocked", "sandbox-bff"));
        Assert.False(loaded.Matches("user.deleted", null));
    }

    [Fact]
    public async Task RecordDelivery_UpdatesOutcome_WithoutOverwritingSettingsChangedMeanwhile()
    {
        EventSubscription subscription = EventSubscription.Create("Профили", "https://hooks.example.test/a", [], null, "secret", Now, null);
        await InScopeAsync<IEventSubscriptionStore>(store => store.AddAsync(subscription, CancellationToken.None));

        // Админ меняет подписку, пока доставка записывает итог: оба изменения должны сохраниться.
        await InScopeAsync<IEventSubscriptionStore>(async store =>
        {
            EventSubscription editing = (await store.FindAsync(subscription.Id, CancellationToken.None))!;
            await store.RecordDeliveryAsync(subscription.Id, "Получатель ответил HTTP 503.", Now.AddMinutes(1), CancellationToken.None);
            editing.Update("Профили v2", "https://hooks.example.test/v2", ["user.deleted"], null, enabled: true, Now.AddMinutes(2));
            await store.SaveAsync(editing, CancellationToken.None);
        });
        await InScopeAsync<IEventSubscriptionStore>(store => store.RecordDeliveryAsync(subscription.Id, null, Now.AddMinutes(3), CancellationToken.None));

        EventSubscription loaded = (await InScopeAsync<IEventSubscriptionStore, EventSubscription?>(store => store.FindAsync(subscription.Id, CancellationToken.None)))!;
        Assert.Equal("Профили v2", loaded.Name);
        Assert.Equal(["user.deleted"], loaded.EventTypes);
        Assert.Equal(Now.AddMinutes(3), loaded.LastSuccessAt);
        Assert.Equal(Now.AddMinutes(1), loaded.LastFailureAt);
        Assert.Null(loaded.LastError);
    }

    [Fact]
    public async Task RecordDelivery_OfDeletedSubscription_DoesNothing()
    {
        await InScopeAsync<IEventSubscriptionStore>(store => store.RecordDeliveryAsync(Guid.CreateVersion7(), "ошибка", Now, CancellationToken.None));
    }

    [Fact]
    public async Task ExternalEvent_IsRecordedOnce_WithItsQueueMessages_InOneTransaction()
    {
        OutboxEvent[] events = [new("user.created", "sub1:user1", "{\"n\":1}"), new("user.created", "sub2:user1", "{\"n\":2}")];

        bool first = await InScopeAsync<IExternalEventStore, bool>(store => store.RecordAsync("created:u1", Now, events, CancellationToken.None));
        bool repeat = await InScopeAsync<IExternalEventStore, bool>(store => store.RecordAsync("created:u1", Now, events, CancellationToken.None));

        Assert.True(first);
        Assert.False(repeat);
        Assert.Equal(2, await CountAsync("outbox_messages"));
        Assert.Equal(1, await CountAsync("processed_external_events"));
    }

    [Fact]
    public async Task ExternalEvent_WithoutSubscribers_IsRemembered_WithNoQueueMessages()
    {
        Assert.True(await InScopeAsync<IExternalEventStore, bool>(store => store.RecordAsync("created:u2", Now, [], CancellationToken.None)));

        Assert.Equal(0, await CountAsync("outbox_messages"));
        Assert.Equal(1, await CountAsync("processed_external_events"));
    }

    [Fact]
    public async Task ExternalEvent_FailsToQueue_IsNotRemembered_SoNextPollRetries()
    {
        var tooLong = new OutboxEvent(new string('x', 101), "k", "{}");

        await Assert.ThrowsAnyAsync<Exception>(() => InScopeAsync<IExternalEventStore, bool>(store => store.RecordAsync("created:u3", Now, [tooLong], CancellationToken.None)));

        Assert.Equal(0, await CountAsync("processed_external_events"));
        Assert.True(await InScopeAsync<IExternalEventStore, bool>(store => store.RecordAsync("created:u3", Now, [new OutboxEvent("user.created", "k", "{}")], CancellationToken.None)));
    }

    [Fact]
    public async Task ExternalEvent_FoundByTwoInstancesAtOnce_IsQueuedOnce()
    {
        OutboxEvent[] events = [new("user.deleted", "sub1:user9", "{}")];

        bool[] results = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(_ => InScopeAsync<IExternalEventStore, bool>(store => store.RecordAsync("deleted:u9", Now, events, CancellationToken.None))));

        Assert.Single(results, true);
        Assert.Equal(1, await CountAsync("outbox_messages"));
    }

    [Fact]
    public async Task Cursor_OnlyMovesForward_AndIsPerSource()
    {
        Assert.Null(await InScopeAsync<IExternalEventStore, DateTimeOffset?>(store => store.GetCursorAsync("keycloak", CancellationToken.None)));

        await InScopeAsync<IExternalEventStore>(store => store.SetCursorAsync("keycloak", Now, CancellationToken.None));
        await InScopeAsync<IExternalEventStore>(store => store.SetCursorAsync("keycloak", Now.AddMinutes(5), CancellationToken.None));
        await InScopeAsync<IExternalEventStore>(store => store.SetCursorAsync("keycloak", Now.AddMinutes(1), CancellationToken.None)); // отстающий экземпляр
        await InScopeAsync<IExternalEventStore>(store => store.SetCursorAsync("other", Now.AddDays(1), CancellationToken.None));

        Assert.Equal(Now.AddMinutes(5), await InScopeAsync<IExternalEventStore, DateTimeOffset?>(store => store.GetCursorAsync("keycloak", CancellationToken.None)));
        Assert.Equal(Now.AddDays(1), await InScopeAsync<IExternalEventStore, DateTimeOffset?>(store => store.GetCursorAsync("other", CancellationToken.None)));
    }

    [Fact]
    public async Task Purge_ForgetsOnlyOldFingerprints()
    {
        await InScopeAsync<IExternalEventStore, bool>(store => store.RecordAsync("old", Now.AddDays(-40), [], CancellationToken.None));
        await InScopeAsync<IExternalEventStore, bool>(store => store.RecordAsync("fresh", Now, [], CancellationToken.None));

        int deleted = await InScopeAsync<IExternalEventStore, int>(store => store.PurgeAsync(Now.AddDays(-30), CancellationToken.None));

        Assert.Equal(1, deleted);
        Assert.Equal(1, await CountAsync("processed_external_events"));
    }

    private async Task<long> CountAsync(string table)
    {
        // Имя таблицы — только из тестов выше (константы), не ввод пользователя.
        string sql = table switch
        {
            "outbox_messages" => "select count(*) from auth.outbox_messages",
            "processed_external_events" => "select count(*) from auth.processed_external_events",
            _ => throw new ArgumentOutOfRangeException(nameof(table)),
        };
        await using NpgsqlConnection connection = await Fixture.OpenDatabaseAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
