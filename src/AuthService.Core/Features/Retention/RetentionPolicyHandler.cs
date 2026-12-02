using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Events;
using AuthService.Core.Features.Outbox;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace AuthService.Core.Features.Retention;

/// <summary>
/// Таблица политики хранения (15.4): срок по каждому виду данных из настроек сервиса (Retention, Outbox, Events) и настройки realm Keycloak,
/// плюс когда очистка последний раз работала. Ничего не меняет. Не удалось прочитать Keycloak — срок событий входа «не известен», остальное отдаётся.
/// </summary>
public sealed class RetentionPolicyHandler(
    IOptions<RetentionOptions> retention,
    IOptions<OutboxOptions> outbox,
    IOptions<EventsOptions> events,
    IIdentityAdmin identityAdmin,
    RetentionState state)
{
    public const string SOURCE_SERVICE = "service";
    public const string SOURCE_OUTBOX = "outbox";
    public const string SOURCE_KEYCLOAK = "keycloak";

    public const string OUTBOX_DELIVERED = "outbox_delivered";
    public const string OUTBOX_DEAD = "outbox_dead";
    public const string PROCESSED_EVENTS = "processed_events";
    public const string KEYCLOAK_EVENTS = "keycloak_events";

    public async Task<Result<RetentionPolicyResponse, Error>> GetAsync(CancellationToken cancellationToken)
    {
        RetentionOptions options = retention.Value;
        RetentionRuleResponse keycloakEvents = await KeycloakEventsAsync(cancellationToken);
        TimeSpan? interval = options.Interval;

        List<RetentionRuleResponse> rules =
        [
            Service(
                RetentionKinds.AUDIT,
                "Журнал действий",
                options.AuditDays,
                "Записи о действиях сотрудников и людей: смена роли, блокировка, согласие, удаление аккаунта. Срок считается от времени записи."),
            Service(
                RetentionKinds.LOGIN_DEVICES,
                "Устройства входа",
                options.LoginDeviceDays,
                "Браузер и устройство, с которого начата сессия (для списка сессий и истории входов). Запись одна на сессию; срок считается от входа, "
                + "с которого она начата (каждый новый вход — новая запись)."),
            Service(
                RetentionKinds.INVITATIONS,
                "Приглашения сотрудников",
                options.InvitationDays,
                "Принятые, просроченные и отозванные приглашения: срок считается от перехода в статус. Ожидающие приглашения не удаляются."),
            Service(
                RetentionKinds.ACCOUNT_DELETIONS,
                "Запросы на удаление аккаунта",
                options.AccountDeletionDays,
                "Завершённые и отменённые запросы: срок считается от завершения. Остановленные (человек — последний админ приложения) хранятся "
                + (options.AccountDeletionBlockedDays > 0 ? $"{options.AccountDeletionBlockedDays} дн." : "без срока")
                + " с остановки: пока человек не попросит снова. Ожидающие запросы не удаляются."),
            Outbox(
                OUTBOX_DELIVERED,
                "Очередь событий: доставленные",
                Math.Max(1, outbox.Value.RetentionDays),
                "Доставленные подписчикам события (Outbox:RetentionDays). Настраивается в секции Outbox, очищается доставкой событий."),
            Outbox(
                OUTBOX_DEAD,
                "Очередь событий: недоставленные",
                Math.Max(1, outbox.Value.DeadRetentionDays),
                "События, которые не удалось доставить после всех попыток (Outbox:DeadRetentionDays): в них данные о людях, разобрать нужно раньше."),
            Outbox(
                PROCESSED_EVENTS,
                "Принятые события Keycloak",
                Math.Max(1, events.Value.ProcessedRetentionDays),
                "Отпечатки уже обработанных событий Keycloak, чтобы не взять событие дважды (Events:ProcessedRetentionDays)."),
            keycloakEvents,
        ];

        return new RetentionPolicyResponse(interval is not null, interval is { } period ? (int)Math.Ceiling(period.TotalSeconds) : 0, rules);
    }

    private RetentionRuleResponse Service(string kind, string title, int days, string description)
    {
        RetentionRun? run = state.Get(kind);
        return new RetentionRuleResponse(
            kind, title, days > 0 ? days : null, SOURCE_SERVICE, description, run?.LastRunAt, run?.LastDeleted, run?.TotalDeleted);
    }

    private static RetentionRuleResponse Outbox(string kind, string title, int days, string description) =>
        new(kind, title, days, SOURCE_OUTBOX, description, null, null, null);

    private async Task<RetentionRuleResponse> KeycloakEventsAsync(CancellationToken cancellationToken)
    {
        const string title = "События входа Keycloak";
        Result<LoginEventsSettings, Error> settings = await identityAdmin.GetLoginEventsSettingsAsync(cancellationToken);
        if (settings.IsFailure)
        {
            return new RetentionRuleResponse(
                KEYCLOAK_EVENTS, title, null, SOURCE_KEYCLOAK, "Входы, ошибки входа и выходы. Срок задаёт realm Keycloak; сейчас прочитать его не удалось.", null, null, null);
        }

        if (!settings.Value.Enabled)
        {
            return new RetentionRuleResponse(
                KEYCLOAK_EVENTS, title, null, SOURCE_KEYCLOAK, "Входы, ошибки входа и выходы. В realm Keycloak журнал событий выключен — события не сохраняются.", null, null, null);
        }

        long seconds = settings.Value.ExpirationSeconds ?? 0;
        int? days = seconds > 0 ? (int)Math.Min(int.MaxValue, (seconds + 86399) / 86400) : null;
        string description = days is null
            ? "Входы, ошибки входа и выходы. Срок задаёт realm Keycloak (eventsExpiration); сейчас он не задан — события не удаляются."
            : "Входы, ошибки входа и выходы. Срок задаёт realm Keycloak (eventsExpiration), сервис его не меняет.";
        return new RetentionRuleResponse(KEYCLOAK_EVENTS, title, days, SOURCE_KEYCLOAK, description, null, null, null);
    }
}
