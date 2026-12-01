using System.Text.Json;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Events;
using AuthService.Domain.Events;
using AuthService.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// 14.2: события Keycloak (создан, удалён, сменил почту) берутся из его журнала опросом. Первый опрос только запоминает «сейчас» (прошлое не рассылается),
/// повторные опросы и два экземпляра не создают второго события, сбой Keycloak не сдвигает позицию.
/// </summary>
public sealed class KeycloakEventsPollerTests
{
    private static readonly DateTimeOffset s_start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeIdentityAdmin _keycloak = new();
    private readonly InMemoryEventSubscriptions _subscriptions = new();
    private readonly InMemoryExternalEvents _external = new();
    private readonly ManualTime _time = new(s_start);
    private readonly Guid _user = Guid.CreateVersion7();

    [Fact]
    public async Task FirstPoll_OnlyRemembersNow_OldEventsAreNotSent()
    {
        await SubscribeAsync();
        _keycloak.LoginEvents.Add(UserEvent("REGISTER", s_start.AddMinutes(-30)));
        KeycloakEventsPoller poller = Create();

        Assert.Equal(0, await poller.PollOnceAsync(CancellationToken.None));

        Assert.Empty(_external.Queued);
        Assert.Equal(s_start, await _external.GetCursorAsync(ExternalEventCursor.KEYCLOAK, CancellationToken.None));
    }

    [Fact]
    public async Task Registered_QueuesUserCreated_OnceNoMatterHowManyPolls()
    {
        EventSubscription subscription = await SubscribeAsync();
        KeycloakEventsPoller poller = Create();
        await poller.PollOnceAsync(CancellationToken.None);
        _time.Advance(TimeSpan.FromSeconds(20));
        _keycloak.LoginEvents.Add(UserEvent("REGISTER", _time.GetUtcNow().AddSeconds(-5)));

        Assert.Equal(1, await poller.PollOnceAsync(CancellationToken.None));
        _time.Advance(TimeSpan.FromSeconds(15));
        Assert.Equal(0, await poller.PollOnceAsync(CancellationToken.None)); // то же событие, перекрывающееся чтение
        Assert.Equal(0, await Create().PollOnceAsync(CancellationToken.None)); // второй экземпляр сервиса

        OutboxEvent queued = Assert.Single(_external.Queued);
        Assert.Equal(EventTypes.USER_CREATED, queued.Type);
        JsonElement payload = JsonDocument.Parse(queued.PayloadJson).RootElement;
        Assert.Equal(subscription.Id, payload.GetProperty("subscriptionId").GetGuid());
        Assert.Equal(_user, payload.GetProperty("userId").GetGuid());
        Assert.Equal("keycloak", payload.GetProperty("data").GetProperty("source").GetString());
    }

    [Fact]
    public async Task SameUserCreatedByRegistrationAndAdminEvent_IsOneEvent()
    {
        await SubscribeAsync();
        KeycloakEventsPoller poller = Create();
        await poller.PollOnceAsync(CancellationToken.None);
        _time.Advance(TimeSpan.FromSeconds(20));
        _keycloak.LoginEvents.Add(UserEvent("REGISTER", _time.GetUtcNow().AddSeconds(-5)));
        _keycloak.AdminEvents.Add(new AdminEvent(_time.GetUtcNow().AddSeconds(-5), "CREATE", "USER", $"users/{_user}"));

        await poller.PollOnceAsync(CancellationToken.None);

        Assert.Single(_external.Queued);
    }

    [Fact]
    public async Task Deleted_ByConsoleAdminEvent_AndByAccountDeletion_QueueUserDeleted()
    {
        await SubscribeAsync();
        KeycloakEventsPoller poller = Create();
        await poller.PollOnceAsync(CancellationToken.None);
        _time.Advance(TimeSpan.FromSeconds(20));
        Guid other = Guid.CreateVersion7();
        _keycloak.AdminEvents.Add(new AdminEvent(_time.GetUtcNow().AddSeconds(-4), "DELETE", "USER", $"users/{_user}"));
        _keycloak.LoginEvents.Add(UserEvent("DELETE_ACCOUNT", _time.GetUtcNow().AddSeconds(-3), user: other));

        Assert.Equal(2, await poller.PollOnceAsync(CancellationToken.None));

        Assert.All(_external.Queued, queued => Assert.Equal(EventTypes.USER_DELETED, queued.Type));
        Assert.Equal(
            [.. new[] { _user, other }.Order()],
            [.. _external.Queued.Select(queued => JsonDocument.Parse(queued.PayloadJson).RootElement.GetProperty("userId").GetGuid()).Order()]);
    }

    [Fact]
    public async Task EmailChanged_CarriesOldAndNewAddress()
    {
        await SubscribeAsync();
        KeycloakEventsPoller poller = Create();
        await poller.PollOnceAsync(CancellationToken.None);
        _time.Advance(TimeSpan.FromSeconds(20));
        _keycloak.LoginEvents.Add(UserEvent(
            "UPDATE_EMAIL",
            _time.GetUtcNow().AddSeconds(-2),
            details: new Dictionary<string, string> { ["previous_email"] = "old@example.test", ["updated_email"] = "new@example.test" }));

        await poller.PollOnceAsync(CancellationToken.None);

        OutboxEvent queued = Assert.Single(_external.Queued);
        Assert.Equal(EventTypes.USER_EMAIL_CHANGED, queued.Type);
        JsonElement email = JsonDocument.Parse(queued.PayloadJson).RootElement.GetProperty("data").GetProperty("email");
        Assert.Equal("old@example.test", email.GetProperty("old").GetString());
        Assert.Equal("new@example.test", email.GetProperty("new").GetString());
    }

    [Fact]
    public async Task ChildResourceOfUser_IsNotAUserEvent()
    {
        await SubscribeAsync();
        KeycloakEventsPoller poller = Create();
        await poller.PollOnceAsync(CancellationToken.None);
        _time.Advance(TimeSpan.FromSeconds(20));
        _keycloak.AdminEvents.Add(new AdminEvent(_time.GetUtcNow().AddSeconds(-2), "CREATE", "USER", $"users/{_user}/role-mappings/clients/abc"));

        Assert.Equal(0, await poller.PollOnceAsync(CancellationToken.None));
        Assert.Empty(_external.Queued);
    }

    [Fact]
    public async Task NoSubscriptions_EventIsRemembered_SoALaterSubscriptionDoesNotGetHistory()
    {
        KeycloakEventsPoller poller = Create();
        await poller.PollOnceAsync(CancellationToken.None);
        _time.Advance(TimeSpan.FromSeconds(20));
        _keycloak.LoginEvents.Add(UserEvent("REGISTER", _time.GetUtcNow().AddSeconds(-5)));
        await poller.PollOnceAsync(CancellationToken.None);

        await SubscribeAsync();
        _time.Advance(TimeSpan.FromSeconds(20));
        await poller.PollOnceAsync(CancellationToken.None);

        Assert.Empty(_external.Queued);
        Assert.Equal(1, _external.Fingerprints);
    }

    [Fact]
    public async Task KeycloakDown_Throws_CursorStays_NextPollTakesTheEvent()
    {
        await SubscribeAsync();
        KeycloakEventsPoller poller = Create();
        await poller.PollOnceAsync(CancellationToken.None);
        _time.Advance(TimeSpan.FromSeconds(20));
        _keycloak.LoginEvents.Add(UserEvent("REGISTER", _time.GetUtcNow().AddSeconds(-5)));
        _keycloak.EventsUnavailable = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => poller.PollOnceAsync(CancellationToken.None));
        Assert.Equal(s_start, await _external.GetCursorAsync(ExternalEventCursor.KEYCLOAK, CancellationToken.None));

        _keycloak.EventsUnavailable = false;
        Assert.Equal(1, await poller.PollOnceAsync(CancellationToken.None));
    }

    [Fact]
    public async Task EventStillInOverlapWindow_IsFound_EvenIfItAppearedLate()
    {
        // Keycloak записал событие с временем чуть раньше позиции (часы, задержка записи): перекрытие его подбирает.
        await SubscribeAsync();
        KeycloakEventsPoller poller = Create();
        await poller.PollOnceAsync(CancellationToken.None);
        _time.Advance(TimeSpan.FromSeconds(60));
        _keycloak.LoginEvents.Add(UserEvent("REGISTER", s_start.AddMinutes(-2)));

        Assert.Equal(1, await poller.PollOnceAsync(CancellationToken.None));
    }

    private LoginEvent UserEvent(string type, DateTimeOffset at, Guid? user = null, IReadOnlyDictionary<string, string>? details = null) =>
        new(at, type, user ?? _user, "10.0.0.1", "sandbox-bff", null, null, null, details);

    private async Task<EventSubscription> SubscribeAsync()
    {
        EventSubscription subscription = EventSubscription.Create("Профили", "https://hooks.example.test/e", [], null, "protected", s_start, null);
        await _subscriptions.AddAsync(subscription, CancellationToken.None);
        return subscription;
    }

    private KeycloakEventsPoller Create()
    {
        ServiceProvider services = new ServiceCollection()
            .AddSingleton<IIdentityAdmin>(_keycloak)
            .AddSingleton<IEventSubscriptionStore>(_subscriptions)
            .AddSingleton<IExternalEventStore>(_external)
            .AddSingleton<TimeProvider>(_time)
            .AddLogging()
            .AddScoped<UserEvents>()
            .BuildServiceProvider();
        return new KeycloakEventsPoller(
            services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new EventsOptions { KeycloakPollSeconds = 15 }),
            _time,
            NullLogger<KeycloakEventsPoller>.Instance);
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
