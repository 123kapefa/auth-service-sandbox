namespace AuthService.Contracts.Admin;

/// <summary>
/// Хранение данных (15.4) — GET /auth/admin/retention: сколько и где сервис хранит данные о людях и когда очищает. Только чтение:
/// сроки задаёт оператор в настройках сервиса (секции Retention, Outbox, Events), срок событий входа — настройка realm Keycloak.
/// </summary>
/// <param name="CleanupEnabled">Фоновая очистка включена на этом сервисе.</param>
/// <param name="RunEverySeconds">Как часто запускается очистка, секунды; 0 — выключена.</param>
/// <param name="Rules">Виды данных и их сроки.</param>
public sealed record RetentionPolicyResponse(bool CleanupEnabled, int RunEverySeconds, IReadOnlyList<RetentionRuleResponse> Rules);

/// <summary>Один вид данных.</summary>
/// <param name="Kind">Код вида: audit, login_devices, invitations, account_deletions, outbox_delivered, outbox_dead, processed_events, keycloak_events.</param>
/// <param name="Title">Название вида данных.</param>
/// <param name="Days">Срок хранения в днях; null — не удаляется (срок выключен) или не удалось узнать (Keycloak недоступен).</param>
/// <param name="Source">Откуда срок: service (настройки сервиса, секция Retention), outbox (очередь событий: секции Outbox и Events), keycloak (настройка realm).</param>
/// <param name="Description">Что хранится и с какого момента считается срок.</param>
/// <param name="LastRunAt">Когда очистка этого вида последний раз выполнялась на этой реплике с запуска сервиса; null — ещё не было или очищает не сервис.</param>
/// <param name="LastDeleted">Сколько удалила последняя очистка.</param>
/// <param name="TotalDeleted">Сколько удалено с запуска сервиса на этой реплике.</param>
public sealed record RetentionRuleResponse(
    string Kind,
    string Title,
    int? Days,
    string Source,
    string Description,
    DateTimeOffset? LastRunAt,
    int? LastDeleted,
    long? TotalDeleted);
