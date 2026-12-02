using AuthService.Core.Abstractions;
using AuthService.Domain.AuditLog;
using AuthService.Domain.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace AuthService.Infrastructure.Postgres.AuditLog;

/// <summary>Журнал в таблице auth.audit_entries.</summary>
internal sealed class EfAuditLog(AuthDbContext db) : IAuditLog
{
    public async Task RecordAsync(AuditEntry entry, IReadOnlyList<OutboxEvent> events, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(events);

        db.AuditEntries.Add(entry);
        if (events.Count == 0)
        {
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        // Журнал и события — одна транзакция: либо есть всё, либо ничего. Порядок событий одного ключа: номер (sequence) выдаёт база при вставке, а коммиты двух
        // параллельных транзакций могут пойти в обратном порядке, и доставка увидела бы большее событие раньше меньшего. Поэтому перед вставкой транзакция берёт
        // блокировку по ключу (до конца транзакции): писатели одного ключа идут по очереди, и порядок номеров совпадает с порядком коммитов.
        // Ключи берутся по возрастанию: два события разных ключей в двух транзакциях не заблокируют друг друга намертво.
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        foreach (string key in events.Select(outboxEvent => outboxEvent.Key).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
        }

        foreach (OutboxEvent outboxEvent in events)
        {
            db.OutboxMessages.Add(OutboxMessage.Create(entry.OccurredAt, outboxEvent.Type, outboxEvent.Key, outboxEvent.PayloadJson));
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task EraseUserAsync(Guid userId, IReadOnlyCollection<Guid> relatedObjectIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(relatedObjectIds);

        Guid[] related = [.. relatedObjectIds];
        string[] withPersonalDetails = [.. AuditActions.WithPersonalDetails];

        // Подробности, где лежат телефон или почта человека (смена номера, письмо для сброса пароля).
        await db.AuditEntries
            .Where(entry => entry.ObjectId == userId && withPersonalDetails.Contains(entry.Action))
            .ExecuteUpdateAsync(setters => setters.SetProperty(entry => entry.Changes, "{}"), cancellationToken);

        // Как звался объект (логин — телефон или почта; адрес приглашения).
        await db.AuditEntries
            .Where(entry => entry.ObjectId == userId || related.Contains(entry.ObjectId))
            .ExecuteUpdateAsync(setters => setters.SetProperty(entry => entry.ObjectName, (string?)null), cancellationToken);

        // Исполнитель записан по телефону.
        await db.AuditEntries
            .Where(entry => entry.ActorId == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(entry => entry.ActorName, (string?)null), cancellationToken);
    }

    public async Task<AuditPage> SearchAsync(AuditQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        IQueryable<AuditEntry> entries = db.AuditEntries.AsNoTracking();
        if (query.ObjectId is { } objectId)
        {
            entries = entries.Where(entry => entry.ObjectId == objectId);
        }

        if (query.ActorId is { } actorId)
        {
            entries = entries.Where(entry => entry.ActorId == actorId);
        }

        if (!string.IsNullOrWhiteSpace(query.Action))
        {
            entries = entries.Where(entry => entry.Action == query.Action);
        }

        if (!string.IsNullOrWhiteSpace(query.App))
        {
            entries = entries.Where(entry => entry.App == query.App);
        }

        if (query.From is { } from)
        {
            entries = entries.Where(entry => entry.OccurredAt >= from);
        }

        if (query.To is { } to)
        {
            entries = entries.Where(entry => entry.OccurredAt <= to);
        }

        List<AuditEntry> page = await entries
            .OrderByDescending(entry => entry.OccurredAt)
            .ThenByDescending(entry => entry.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize + 1)
            .ToListAsync(cancellationToken);

        return new AuditPage([.. page.Take(query.PageSize)], page.Count > query.PageSize);
    }
    public async Task<int> PurgeAsync(DateTimeOffset before, int batchSize, CancellationToken cancellationToken)
    {
        // Пачка: сначала идентификаторы самых старых (по индексу occurred_at), потом удаление по ним. Две реплики, взявшие одни и те же строки, не мешают
        // друг другу: удаляется то, что ещё есть, а считается то, что удалил именно этот вызов.
        List<Guid> ids = await db.AuditEntries
            .Where(entry => entry.OccurredAt < before)
            .OrderBy(entry => entry.OccurredAt)
            .Select(entry => entry.Id)
            .Take(batchSize)
            .ToListAsync(cancellationToken);
        return ids.Count == 0 ? 0 : await db.AuditEntries.Where(entry => ids.Contains(entry.Id)).ExecuteDeleteAsync(cancellationToken);
    }
}
