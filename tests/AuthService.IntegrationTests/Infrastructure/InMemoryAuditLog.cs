using System.Collections.Concurrent;
using AuthService.Core.Abstractions;
using AuthService.Domain.AuditLog;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>Журнал в памяти вместо Postgres; Broken — журнал «упал».</summary>
public sealed class InMemoryAuditLog : IAuditLog
{
    private readonly ConcurrentQueue<AuditEntry> _entries = new();

    public bool Broken { get; set; }

    public IReadOnlyList<AuditEntry> Entries => [.. _entries];

    public void Reset()
    {
        _entries.Clear();
        _events.Clear();
        Broken = false;
    }

    /// <summary>События, записанные вместе с записями журнала (outbox): по ним тесты проверяют, что действие записало событие.</summary>
    public IReadOnlyList<OutboxEvent> Events => [.. _events];

    private readonly ConcurrentQueue<OutboxEvent> _events = new();

    public Task RecordAsync(AuditEntry entry, IReadOnlyList<OutboxEvent> events, CancellationToken cancellationToken)
    {
        if (Broken)
        {
            throw new InvalidOperationException("Журнал недоступен.");
        }

        _entries.Enqueue(entry);
        foreach (OutboxEvent outboxEvent in events)
        {
            _events.Enqueue(outboxEvent);
        }

        return Task.CompletedTask;
    }

    public Task EraseUserAsync(Guid userId, IReadOnlyCollection<Guid> relatedObjectIds, CancellationToken cancellationToken)
    {
        foreach (AuditEntry entry in _entries)
        {
            if (entry.ObjectId == userId && AuditActions.WithPersonalDetails.Contains(entry.Action))
            {
                Set(entry, nameof(AuditEntry.Changes), "{}");
            }

            if (entry.ObjectId == userId || relatedObjectIds.Contains(entry.ObjectId))
            {
                Set(entry, nameof(AuditEntry.ObjectName), null);
            }

            if (entry.ActorId == userId)
            {
                Set(entry, nameof(AuditEntry.ActorName), null);
            }
        }

        return Task.CompletedTask;
    }

    public Task<int> PurgeAsync(DateTimeOffset before, int batchSize, CancellationToken cancellationToken)
    {
        if (Broken)
        {
            throw new InvalidOperationException("Журнал недоступен.");
        }

        // Очередь только дополняется: пересобираем без самых старых (не больше batchSize), порядок записей сохраняем.
        AuditEntry[] expired = [.. _entries.Where(entry => entry.OccurredAt < before).OrderBy(entry => entry.OccurredAt).Take(batchSize)];
        HashSet<Guid> ids = [.. expired.Select(entry => entry.Id)];
        AuditEntry[] kept = [.. _entries.Where(entry => !ids.Contains(entry.Id))];
        _entries.Clear();
        foreach (AuditEntry entry in kept)
        {
            _entries.Enqueue(entry);
        }

        return Task.FromResult(expired.Length);
    }

    private static void Set(AuditEntry entry, string property, object? value) =>
        typeof(AuditEntry).GetProperty(property)!.GetSetMethod(nonPublic: true)!.Invoke(entry, [value]);

    public Task<AuditPage> SearchAsync(AuditQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        List<AuditEntry> found =
        [
            .. _entries
                .Where(entry => query.ObjectId is null || entry.ObjectId == query.ObjectId)
                .Where(entry => query.ActorId is null || entry.ActorId == query.ActorId)
                .Where(entry => query.Action is null || entry.Action == query.Action)
                .Where(entry => query.App is null || entry.App == query.App)
                .Where(entry => query.From is null || entry.OccurredAt >= query.From)
                .Where(entry => query.To is null || entry.OccurredAt <= query.To)
                .OrderByDescending(entry => entry.OccurredAt)
                .Skip((query.Page - 1) * query.PageSize)
                .Take(query.PageSize + 1),
        ];
        return Task.FromResult(new AuditPage([.. found.Take(query.PageSize)], found.Count > query.PageSize));
    }
}
