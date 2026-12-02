using System.Text.Json;
using System.Text.Json.Nodes;
using AuthService.Core.Abstractions;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>
/// Очередь доставки в памяти вместо Postgres: доставкой тесты не занимаются (диспетчер ничего не берёт), а удаление аккаунта обезличивает события человека —
/// как <c>EfOutboxStore.AnonymizeUserEventsAsync</c>: у user.phone_changed и user.email_changed с ключом «подписка:пользователь» data становится {}.
/// </summary>
public sealed class InMemoryOutbox : IOutboxStore
{
    private readonly Lock _lock = new();
    private readonly List<OutboxEvent> _items = [];

    public IReadOnlyList<OutboxEvent> Items
    {
        get
        {
            lock (_lock)
            {
                return [.. _items];
            }
        }
    }

    /// <summary>Обезличивание «падает» (база недоступна): стирание данных после удаления в Keycloak не доходит до конца.</summary>
    public bool FailAnonymize { get; set; }

    public void Reset()
    {
        lock (_lock)
        {
            _items.Clear();
            FailAnonymize = false;
        }
    }

    public void Add(OutboxEvent message)
    {
        lock (_lock)
        {
            _items.Add(message);
        }
    }

    public Task<int> AnonymizeUserEventsAsync(Guid userId, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (FailAnonymize)
            {
                throw new InvalidOperationException("База недоступна.");
            }

            int changed = 0;
            for (int index = 0; index < _items.Count; index++)
            {
                OutboxEvent item = _items[index];
                if (item.Type is not ("user.phone_changed" or "user.email_changed") || !item.Key.EndsWith($":{userId:N}", StringComparison.Ordinal))
                {
                    continue;
                }

                JsonObject payload = JsonNode.Parse(item.PayloadJson)!.AsObject();
                payload["data"] = new JsonObject();
                _items[index] = item with { PayloadJson = payload.ToJsonString() };
                changed++;
            }

            return Task.FromResult(changed);
        }
    }

    public Task<IReadOnlyList<OutboxDelivery>> ClaimAsync(int batchSize, TimeSpan lease, int maxAttempts, DateTimeOffset now, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<OutboxDelivery>>([]);

    public Task<bool> MarkDeliveredAsync(Guid id, int attempt, DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(false);

    public Task<bool> MarkFailedAsync(Guid id, int attempt, string error, DateTimeOffset nextAttemptAt, bool dead, DateTimeOffset now, CancellationToken cancellationToken) =>
        Task.FromResult(false);

    public Task<bool> RenewLeaseAsync(Guid id, int attempt, TimeSpan lease, DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(false);

    public Task ReleaseAsync(Guid id, int attempt, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<OutboxState> StateAsync(DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(new OutboxState(0, 0, 0));

    public Task<int> PurgeAsync(DateTimeOffset deliveredBefore, DateTimeOffset deadBefore, CancellationToken cancellationToken) => Task.FromResult(0);
}
