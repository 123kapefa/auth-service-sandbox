using AuthService.Core.Abstractions;
using AuthService.Domain.Events;
using AuthService.Domain.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace AuthService.Infrastructure.Postgres.Events;

/// <summary>Позиция опроса Keycloak и отпечатки взятых событий (auth.external_event_cursors, auth.processed_external_events).</summary>
internal sealed class EfExternalEventStore(AuthDbContext db) : IExternalEventStore
{
    public async Task<DateTimeOffset?> GetCursorAsync(string source, CancellationToken cancellationToken)
    {
        ExternalEventCursor? cursor = await db.ExternalEventCursors.AsNoTracking().FirstOrDefaultAsync(found => found.Source == source, cancellationToken);
        return cursor?.ReadUntil;
    }

    public async Task SetCursorAsync(string source, DateTimeOffset position, CancellationToken cancellationToken) =>
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO auth.external_event_cursors (source, read_until) VALUES ({source}, {position}) ON CONFLICT (source) DO UPDATE SET read_until = GREATEST(auth.external_event_cursors.read_until, EXCLUDED.read_until)",
            cancellationToken);

    public async Task<bool> RecordAsync(string fingerprint, DateTimeOffset occurredAt, IReadOnlyList<OutboxEvent> events, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(events);

        // Отпечаток и события — одна транзакция: либо событие учтено и поставлено в очередь, либо ничего (тогда следующий опрос повторит). Отпечаток занимает
        // вставка с ON CONFLICT: два экземпляра сервиса, одновременно нашедшие событие, — одно из них получит 0 строк и ничего не поставит в очередь.
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        int inserted = await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO auth.processed_external_events (fingerprint, occurred_at) VALUES ({fingerprint}, {occurredAt}) ON CONFLICT (fingerprint) DO NOTHING",
            cancellationToken);
        if (inserted == 0)
        {
            return false;
        }

        // Порядок событий одного ключа — как в журнале (EfAuditLog): блокировка по ключу до конца транзакции.
        foreach (string key in events.Select(outboxEvent => outboxEvent.Key).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
        }

        foreach (OutboxEvent outboxEvent in events)
        {
            db.OutboxMessages.Add(OutboxMessage.Create(occurredAt, outboxEvent.Type, outboxEvent.Key, outboxEvent.PayloadJson));
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<int> PurgeAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
        await db.ProcessedExternalEvents.Where(processed => processed.OccurredAt < before).ExecuteDeleteAsync(cancellationToken);
}
