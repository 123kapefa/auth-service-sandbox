namespace AuthService.Core.Features.Retention;

/// <summary>
/// Секция Retention: сроки хранения данных сервиса и расписание фоновой очистки (15.4). Срок — в днях; 0 — этот вид данных не чистить.
/// Сроки outbox и принятых событий Keycloak здесь не заводятся: они в секциях Outbox и Events (на странице «Хранение данных» они показываются рядом).
/// Срок событий входа Keycloak задаёт сам realm (eventsExpiration) — сервис его только показывает. Проверка значений — <see cref="RetentionOptionsValidator"/>.
/// </summary>
public sealed class RetentionOptions
{
    public const string SECTION_NAME = "Retention";

    /// <summary>Самый большой срок: 100 лет — дальше «не чистить» (0) и так понятнее, а дата не выходит за границы типа.</summary>
    public const int MAX_DAYS = 36500;

    /// <summary>Журнал действий (auth.audit_entries): сколько дней хранить запись. 0 — не чистить.</summary>
    public int AuditDays { get; init; } = 365;

    /// <summary>
    /// Устройства входа (auth.login_devices): сколько дней хранить запись с момента входа, с которого начата сессия. Запись одна на сессию, времени
    /// «последнего входа» у устройства нет: каждый новый вход — новая сессия и новая запись. 0 — не чистить.
    /// </summary>
    public int LoginDeviceDays { get; init; } = 180;

    /// <summary>Приглашения в конечных статусах (принято, просрочено, отозвано): сколько дней хранить после перехода в статус. Ожидающие не удаляются. 0 — не чистить.</summary>
    public int InvitationDays { get; init; } = 90;

    /// <summary>Запросы на удаление аккаунта (завершённые и отменённые): сколько дней хранить после завершения. Ожидающие не удаляются. 0 — не чистить.</summary>
    public int AccountDeletionDays { get; init; } = 90;

    /// <summary>
    /// Остановленные запросы на удаление (человек — последний админ приложения): сколько дней хранить после остановки. Запись нужна, пока человек не
    /// попросит снова; старше этого срока — удаляется. 0 — не чистить.
    /// </summary>
    public int AccountDeletionBlockedDays { get; init; } = 180;

    /// <summary>Как часто запускать очистку, минуты. 0 (и RunEverySeconds = 0) — очистка выключена.</summary>
    public int RunEveryMinutes { get; init; } = 60;

    /// <summary>Как часто запускать очистку, секунды; больше 0 — берётся вместо RunEveryMinutes (для стенда и проверок: минута слишком долго). В бою не нужен.</summary>
    public int RunEverySeconds { get; init; }

    /// <summary>Сколько строк удалять за один запрос; очистка повторяет запросы, пока строки есть, — большая очередь не держит блокировки надолго.</summary>
    public int BatchSize { get; init; } = 1000;

    /// <summary>Период очистки; null — выключена.</summary>
    public TimeSpan? Interval =>
        RunEverySeconds > 0 ? TimeSpan.FromSeconds(RunEverySeconds)
        : RunEveryMinutes > 0 ? TimeSpan.FromMinutes(RunEveryMinutes)
        : null;
}
