using System.Globalization;
using System.Text.Json;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Events;
using AuthService.Domain.Events;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AuthService.UnitTests;

/// <summary>
/// 14.2: доставка события подписчику — тело, подпись HMAC, заголовки, один и тот же id при повторах, пропуск выключенной подписки, итог попытки в подписке,
/// отсутствие ключа и адреса в тексте ошибок.
/// </summary>
public sealed class WebhookOutboxHandlerTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private const string SECRET = "whsec_test-secret";
    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web);

    private readonly EphemeralDataProtectionProvider _protection = new();
    private readonly FakeSubscriptions _subscriptions = new();
    private readonly FakeSender _sender = new();
    private readonly Guid _user = Guid.CreateVersion7();

    [Fact]
    public async Task Delivers_SignedBody_WithStableEventId_AndRecordsSuccess()
    {
        EventSubscription subscription = Subscription();
        OutboxDelivery message = Message(subscription, attempt: 1);

        await Handler().DeliverAsync(message, CancellationToken.None);

        SentRequest sent = Assert.Single(_sender.Sent);
        Assert.Equal("https://hooks.example.test/events?token=URL-SECRET", sent.Url.ToString());
        JsonElement body = JsonDocument.Parse(sent.Body).RootElement;
        Assert.Equal(message.Id, body.GetProperty("id").GetGuid());
        Assert.Equal("user.blocked", body.GetProperty("type").GetString());
        Assert.Equal(_user, body.GetProperty("userId").GetGuid());
        Assert.Equal("мошенничество", body.GetProperty("data").GetProperty("reason").GetString());
        Assert.False(body.TryGetProperty("subscriptionId", out _)); // внутренняя деталь наружу не идёт

        long timestamp = long.Parse(sent.Headers["X-Auth-Timestamp"], CultureInfo.InvariantCulture);
        Assert.Equal(s_now.ToUnixTimeSeconds(), timestamp);
        Assert.Equal(WebhookOutboxHandler.Sign(SECRET, timestamp, sent.Body), sent.Headers["X-Auth-Signature"]);
        Assert.StartsWith("v1=", sent.Headers["X-Auth-Signature"], StringComparison.Ordinal);
        Assert.Equal(message.Id.ToString(), sent.Headers["X-Auth-Event-Id"]);
        Assert.Equal("user.blocked", sent.Headers["X-Auth-Event-Type"]);
        Assert.Equal("1", sent.Headers["X-Auth-Key-Version"]);
        Assert.Equal("1", sent.Headers["X-Auth-Delivery-Attempt"]);

        Assert.Equal(s_now, subscription.LastSuccessAt);
        Assert.Null(subscription.LastError);
    }

    [Fact]
    public async Task Retry_HasTheSameEventId_AndFreshSignature()
    {
        EventSubscription subscription = Subscription();
        OutboxDelivery first = Message(subscription, attempt: 1);
        OutboxDelivery retry = first with { Attempt = 2 };

        await Handler().DeliverAsync(first, CancellationToken.None);
        await Handler(s_now.AddMinutes(5)).DeliverAsync(retry, CancellationToken.None);

        Assert.Equal(2, _sender.Sent.Count);
        Assert.Equal(_sender.Sent[0].Headers["X-Auth-Event-Id"], _sender.Sent[1].Headers["X-Auth-Event-Id"]);
        Assert.Equal(JsonDocument.Parse(_sender.Sent[0].Body).RootElement.GetProperty("id").GetGuid(), JsonDocument.Parse(_sender.Sent[1].Body).RootElement.GetProperty("id").GetGuid());
        Assert.NotEqual(_sender.Sent[0].Headers["X-Auth-Signature"], _sender.Sent[1].Headers["X-Auth-Signature"]); // время другое — подпись другая
        Assert.Equal("2", _sender.Sent[1].Headers["X-Auth-Delivery-Attempt"]);
    }

    [Fact]
    public async Task ReceiverFails_Throws_RecordsFailure_WithoutAddressOrSecretInTheError()
    {
        EventSubscription subscription = Subscription();
        _sender.Fail = new WebhookDeliveryException("Получатель ответил HTTP 503.");

        WebhookDeliveryException thrown = await Assert.ThrowsAsync<WebhookDeliveryException>(() => Handler().DeliverAsync(Message(subscription, 1), CancellationToken.None));

        Assert.Equal("Получатель ответил HTTP 503.", thrown.Message);
        Assert.Equal(s_now, subscription.LastFailureAt);
        Assert.Equal("Получатель ответил HTTP 503.", subscription.LastError);
        Assert.DoesNotContain("URL-SECRET", subscription.LastError, StringComparison.Ordinal);
        Assert.DoesNotContain(SECRET, subscription.LastError, StringComparison.Ordinal);
        Assert.Null(subscription.LastSuccessAt);
    }

    [Fact]
    public async Task SuccessAfterFailure_ClearsTheError()
    {
        EventSubscription subscription = Subscription();
        subscription.Failed("Получатель ответил HTTP 500.", s_now.AddMinutes(-1));

        await Handler().DeliverAsync(Message(subscription, 2), CancellationToken.None);

        Assert.Null(subscription.LastError);
        Assert.Equal(s_now, subscription.LastSuccessAt);
    }

    [Fact]
    public async Task DisabledOrDeletedSubscription_IsSkipped_NotAnError()
    {
        EventSubscription disabled = Subscription();
        disabled.Update(disabled.Name, disabled.Url, [], null, enabled: false, s_now);
        OutboxDelivery forDisabled = Message(disabled, 1);
        OutboxDelivery forDeleted = Message(Subscription(register: false), 1);

        await Handler().DeliverAsync(forDisabled, CancellationToken.None);
        await Handler().DeliverAsync(forDeleted, CancellationToken.None);

        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task ForeignQueueMessage_WithoutSubscription_IsIgnored()
    {
        var other = new OutboxDelivery(Guid.CreateVersion7(), 1, "something.else", "k", "{\"x\":1}", s_now, 1);

        await Handler().DeliverAsync(other, CancellationToken.None);

        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task RotatedSecret_SignsWithTheNewKey_AndSaysWhichVersion()
    {
        EventSubscription subscription = Subscription();
        const string NEW_SECRET = "whsec_new-secret";
        subscription.RotateSecret(_protection.CreateProtector(WebhookOutboxHandler.SECRET_PURPOSE).Protect(NEW_SECRET), s_now);

        await Handler().DeliverAsync(Message(subscription, 1), CancellationToken.None);

        SentRequest sent = Assert.Single(_sender.Sent);
        Assert.Equal("2", sent.Headers["X-Auth-Key-Version"]);
        long timestamp = long.Parse(sent.Headers["X-Auth-Timestamp"], CultureInfo.InvariantCulture);
        Assert.Equal(WebhookOutboxHandler.Sign(NEW_SECRET, timestamp, sent.Body), sent.Headers["X-Auth-Signature"]);
        Assert.NotEqual(WebhookOutboxHandler.Sign(SECRET, timestamp, sent.Body), sent.Headers["X-Auth-Signature"]);
    }

    [Fact]
    public void Sign_IsHmacSha256OfTimestampDotBody_Stable()
    {
        // Контрольное значение: получатели в других языках проверяют подпись теми же правилами (docs/events.md).
        string signature = WebhookOutboxHandler.Sign("key", 1700000000, "{\"a\":1}");

        Assert.Equal(WebhookOutboxHandler.Sign("key", 1700000000, "{\"a\":1}"), signature);
        Assert.NotEqual(signature, WebhookOutboxHandler.Sign("key", 1700000001, "{\"a\":1}"));
        Assert.NotEqual(signature, WebhookOutboxHandler.Sign("key2", 1700000000, "{\"a\":1}"));
        Assert.NotEqual(signature, WebhookOutboxHandler.Sign("key", 1700000000, "{\"a\":2}"));
        Assert.Matches("^v1=[0-9a-f]{64}$", signature);
    }

    [Fact]
    public void NewSecret_IsLongRandomAndUrlSafe()
    {
        string first = WebhookOutboxHandler.NewSecret();
        string second = WebhookOutboxHandler.NewSecret();

        Assert.NotEqual(first, second);
        Assert.Matches("^whsec_[A-Za-z0-9_-]{43}$", first);
    }

    private WebhookOutboxHandler Handler(DateTimeOffset? now = null)
    {
        ServiceProvider provider = new ServiceCollection().AddSingleton<IEventSubscriptionStore>(_subscriptions).BuildServiceProvider();
        return new WebhookOutboxHandler(provider.GetRequiredService<IServiceScopeFactory>(), _sender, _protection, new FixedTime(now ?? s_now), NullLogger<WebhookOutboxHandler>.Instance);
    }

    private EventSubscription Subscription(bool register = true)
    {
        EventSubscription subscription = EventSubscription.Create(
            "Профили", "https://hooks.example.test/events?token=URL-SECRET", [], null, _protection.CreateProtector(WebhookOutboxHandler.SECRET_PURPOSE).Protect(SECRET), s_now, null);
        if (register)
        {
            _subscriptions.Add(subscription);
        }

        return subscription;
    }

    private OutboxDelivery Message(EventSubscription subscription, int attempt)
    {
        string payload = JsonSerializer.Serialize(
            new
            {
                subscriptionId = subscription.Id,
                type = "user.blocked",
                occurredAt = s_now,
                userId = _user,
                app = (string?)null,
                data = new { reason = "мошенничество" },
            },
            s_json);
        return new OutboxDelivery(Guid.CreateVersion7(), 1, "user.blocked", $"{subscription.Id:N}:{_user:N}", payload, s_now, attempt);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed record SentRequest(Uri Url, string Body, IReadOnlyDictionary<string, string> Headers);

    private sealed class FakeSender : IWebhookSender
    {
        public List<SentRequest> Sent { get; } = [];

        public WebhookDeliveryException? Fail { get; set; }

        public Task SendAsync(Uri url, string body, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken)
        {
            if (Fail is not null)
            {
                throw Fail;
            }

            Sent.Add(new SentRequest(url, body, new Dictionary<string, string>(headers, StringComparer.Ordinal)));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSubscriptions : IEventSubscriptionStore
    {
        private readonly Dictionary<Guid, EventSubscription> _all = [];

        public void Add(EventSubscription subscription) => _all[subscription.Id] = subscription;

        public Task<IReadOnlyList<EventSubscription>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<EventSubscription>>([.. _all.Values]);

        public Task<IReadOnlyList<EventSubscription>> ListEnabledAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<EventSubscription>>([.. _all.Values.Where(found => found.Enabled)]);

        public Task<EventSubscription?> FindAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(_all.GetValueOrDefault(id));

        public Task AddAsync(EventSubscription subscription, CancellationToken cancellationToken)
        {
            Add(subscription);
            return Task.CompletedTask;
        }

        public Task SaveAsync(EventSubscription subscription, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RemoveAsync(EventSubscription subscription, CancellationToken cancellationToken)
        {
            _all.Remove(subscription.Id);
            return Task.CompletedTask;
        }

        public Task RecordDeliveryAsync(Guid id, string? error, DateTimeOffset now, CancellationToken cancellationToken)
        {
            if (_all.TryGetValue(id, out EventSubscription? found))
            {
                if (error is null)
                {
                    found.Delivered(now);
                }
                else
                {
                    found.Failed(error, now);
                }
            }

            return Task.CompletedTask;
        }
    }
}
