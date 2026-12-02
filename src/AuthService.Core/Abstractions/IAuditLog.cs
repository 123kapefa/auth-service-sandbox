using AuthService.Domain.AuditLog;

namespace AuthService.Core.Abstractions;

/// <summary>Журнал действий сотрудников (таблица auth.audit_entries).</summary>
public interface IAuditLog
{
    Task RecordAsync(AuditEntry entry, CancellationToken cancellationToken) => RecordAsync(entry, [], cancellationToken);

    /// <summary>
    /// Запись журнала и события для доставки (outbox, 14.1) — в одной транзакции: либо есть и запись, и события, либо ничего. События потом доставляются фоном, с повторами.
    /// </summary>
    Task RecordAsync(AuditEntry entry, IReadOnlyList<OutboxEvent> events, CancellationToken cancellationToken);

    /// <summary>Записи по фильтру, новые сверху; на одну больше pageSize не берётся — вместо счётчика hasMore.</summary>
    Task<AuditPage> SearchAsync(AuditQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// Обезличить записи об удалённом человеке (15.3): записи остаются, но в них больше нет его телефона, почты и имени — у записей о нём и об объектах
    /// <paramref name="relatedObjectIds"/> (его приглашения) стирается имя объекта, у его действий — имя исполнителя, а подробности записей, где лежали
    /// телефон или почта (смена номера, сброс пароля), заменяются пустыми. Единственное место, где запись журнала меняется после добавления.
    /// </summary>
    Task EraseUserAsync(Guid userId, IReadOnlyCollection<Guid> relatedObjectIds, CancellationToken cancellationToken);
    /// <summary>
    /// Срок хранения (15.4): удалить не больше <paramref name="batchSize"/> записей старше <paramref name="before"/>; возвращает, сколько удалено.
    /// Это не действие сотрудника и записи журнала не порождает (иначе очистка кормила бы сама себя). Вызывать, пока возвращается <paramref name="batchSize"/>.
    /// </summary>
    Task<int> PurgeAsync(DateTimeOffset before, int batchSize, CancellationToken cancellationToken);
}

/// <summary>Фильтр журнала: все поля необязательны; page — с 1; App — только записи этого приложения.</summary>
public sealed record AuditQuery(
    Guid? ObjectId,
    Guid? ActorId,
    string? Action,
    DateTimeOffset? From,
    DateTimeOffset? To,
    int Page,
    int PageSize,
    string? App = null);

public sealed record AuditPage(IReadOnlyList<AuditEntry> Items, bool HasMore);
