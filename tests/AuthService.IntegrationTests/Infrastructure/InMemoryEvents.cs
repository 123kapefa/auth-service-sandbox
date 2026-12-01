using System.Collections.Concurrent;
using AuthService.Core.Abstractions;
using AuthService.Domain.Events;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>Подписки на события в памяти вместо Postgres.</summary>
public sealed class InMemoryEventSubscriptions : IEventSubscriptionStore
{
    private readonly ConcurrentDictionary<Guid, EventSubscription> _subscriptions = new();

    public IReadOnlyCollection<EventSubscription> All => [.. _subscriptions.Values];

    /// <summary>Чтение подписок «упало»: событие не ставится в очередь, действие всё равно выполнено.</summary>
    public bool Broken { get; set; }

    public void Reset()
    {
        _subscriptions.Clear();
        Broken = false;
    }

    public Task<IReadOnlyList<EventSubscription>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EventSubscription>>([.. _subscriptions.Values.OrderBy(found => found.CreatedAt).ThenBy(found => found.Id)]);

    public Task<IReadOnlyList<EventSubscription>> ListEnabledAsync(CancellationToken cancellationToken)
    {
        if (Broken)
        {
            throw new InvalidOperationException("База недоступна.");
        }

        return Task.FromResult<IReadOnlyList<EventSubscription>>([.. _subscriptions.Values.Where(found => found.Enabled)]);
    }

    public Task<EventSubscription?> FindAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(_subscriptions.GetValueOrDefault(id));

    public Task AddAsync(EventSubscription subscription, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        _subscriptions[subscription.Id] = subscription;
        return Task.CompletedTask;
    }

    public Task SaveAsync(EventSubscription subscription, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task RemoveAsync(EventSubscription subscription, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        _subscriptions.TryRemove(subscription.Id, out _);
        return Task.CompletedTask;
    }

    public Task RecordDeliveryAsync(Guid id, string? error, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_subscriptions.TryGetValue(id, out EventSubscription? subscription))
        {
            if (error is null)
            {
                subscription.Delivered(now);
            }
            else
            {
                subscription.Failed(error, now);
            }
        }

        return Task.CompletedTask;
    }
}

/// <summary>Позиция опроса Keycloak и отпечатки событий в памяти; поставленные в очередь события — в <see cref="Queued"/>.</summary>
public sealed class InMemoryExternalEvents : IExternalEventStore
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _cursors = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _fingerprints = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<OutboxEvent> _queued = new();

    public IReadOnlyList<OutboxEvent> Queued => [.. _queued];

    public int Fingerprints => _fingerprints.Count;

    public void Reset()
    {
        _cursors.Clear();
        _fingerprints.Clear();
        _queued.Clear();
    }

    public Task<DateTimeOffset?> GetCursorAsync(string source, CancellationToken cancellationToken) =>
        Task.FromResult<DateTimeOffset?>(_cursors.TryGetValue(source, out DateTimeOffset position) ? position : null);

    public Task SetCursorAsync(string source, DateTimeOffset position, CancellationToken cancellationToken)
    {
        _cursors.AddOrUpdate(source, position, (_, current) => position > current ? position : current);
        return Task.CompletedTask;
    }

    public Task<bool> RecordAsync(string fingerprint, DateTimeOffset occurredAt, IReadOnlyList<OutboxEvent> events, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(events);
        if (!_fingerprints.TryAdd(fingerprint, occurredAt))
        {
            return Task.FromResult(false);
        }

        foreach (OutboxEvent outboxEvent in events)
        {
            _queued.Enqueue(outboxEvent);
        }

        return Task.FromResult(true);
    }

    public Task<int> PurgeAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        int removed = 0;
        foreach (KeyValuePair<string, DateTimeOffset> pair in _fingerprints.Where(found => found.Value < before))
        {
            if (_fingerprints.TryRemove(pair.Key, out _))
            {
                removed++;
            }
        }

        return Task.FromResult(removed);
    }
}

/// <summary>Отправка вебхуков, которая запоминает запросы: что ушло, кому и с какими заголовками. Fail — получатель «не отвечает».</summary>
public sealed class RecordingWebhookSender : IWebhookSender
{
    private readonly ConcurrentQueue<SentWebhook> _sent = new();

    public IReadOnlyList<SentWebhook> Sent => [.. _sent];

    /// <summary>Что бросить вместо отправки (сбой получателя).</summary>
    public WebhookDeliveryException? Fail { get; set; }

    public void Reset()
    {
        _sent.Clear();
        Fail = null;
    }

    public Task SendAsync(Uri url, string body, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken)
    {
        if (Fail is not null)
        {
            throw Fail;
        }

        _sent.Enqueue(new SentWebhook(url, body, new Dictionary<string, string>(headers, StringComparer.Ordinal)));
        return Task.CompletedTask;
    }
}

public sealed record SentWebhook(Uri Url, string Body, IReadOnlyDictionary<string, string> Headers);
