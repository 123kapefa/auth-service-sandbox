using System.Diagnostics.Metrics;

namespace AuthService.Core;

/// <summary>
/// Метрики сервиса входа (встроенные <see cref="Meter"/> .NET; в Prometheus их отдаёт порт метрик сервиса). Имена в Prometheus:
/// <c>auth_logins_started_total</c>, <c>auth_logins_total{result}</c>, <c>auth_refreshes_total{result}</c>,
/// <c>auth_logouts_total{result}</c>, <c>auth_backchannel_logouts_total{result}</c>, <c>auth_keycloak_requests_total{target,outcome}</c>,
/// <c>auth_keycloak_request_duration_seconds{target}</c>, <c>auth_rate_limited_total{policy}</c>, <c>auth_catalog_cache_total{result}</c>, <c>auth_outbox_messages_total{result}</c>, <c>auth_invitations_total{result}</c>, <c>auth_audit_write_failed_total</c>, <c>auth_webhook_deliveries_total{result}</c>, <c>auth_events_not_queued_total</c>, <c>auth_keycloak_events_polled_total{result}</c>, <c>auth_data_exports_total{result}</c>, <c>auth_support_actions_total{action,result}</c>, <c>auth_support_notices_total{result}</c>, <c>auth_new_device_notices_total{result}</c>. В метках — только короткие перечисления
/// исхода: ни адресов, ни кодов, ни идентификаторов людей и сессий. Проверка токенов и отзыв — <c>PlatformAuthMetrics</c>
/// (пакет Platform.Authentication), ответы Keycloak — здесь же (<see cref="KeycloakRequested"/>).
/// </summary>
public static class AuthMetrics
{
    public const string METER_NAME = "auth";

    private static readonly Meter _meter = new(METER_NAME, "1.0.0");

    private static readonly Counter<long> _loginsStarted = _meter.CreateCounter<long>(
        "logins_started", description: "Начат вход: браузер отправлен на страницу входа Keycloak.");

    private static readonly Counter<long> _logins = _meter.CreateCounter<long>(
        "logins",
        description: "Возврат со страницы входа: success; state_lost (метка входа потеряна или чужая — человек уходит на повторный вход); "
            + "denied (Keycloak отказал или человек отменил); invalid (нет code или state); exchange_rejected (Keycloak не принял код); "
            + "exchange_error (Keycloak недоступен или ответил ошибкой).");

    private static readonly Counter<long> _refreshes = _meter.CreateCounter<long>(
        "refreshes",
        description: "Обновление токенов: ok; no_session (нет refresh-cookie); rejected (Keycloak не принял refresh — сессия закончилась); "
            + "error (Keycloak недоступен или ответил ошибкой).");

    private static readonly Counter<long> _logouts = _meter.CreateCounter<long>(
        "logouts", description: "Выход: ok или error (Keycloak не завершил сессию; cookie удалены в любом случае).");

    private static readonly Counter<long> _backchannelLogouts = _meter.CreateCounter<long>(
        "backchannel_logouts", description: "Сообщения Keycloak о завершённой сессии: ok или rejected (не прошла проверка logout_token).");

    private static readonly Counter<long> _keycloakRequests = _meter.CreateCounter<long>(
        "keycloak_requests",
        description: "Запросы сервиса к Keycloak: target — token, logout, keys, registration, admin, other; outcome — 2xx, 3xx, 4xx, 5xx или error "
            + "(нет соединения, таймаут, отмена).");

    private static readonly Counter<long> _rateLimited = _meter.CreateCounter<long>(
        "rate_limited",
        description: "Запросы, отклонённые ограничением частоты (429): policy — login, refresh, invite (ссылки приглашений), account_deletion (запрос и отмена удаления аккаунта), services (по ключу сервиса), "
            + "services_anonymous (без токена сервиса, по IP), data_export (выгрузка данных человека, 15.2 — по человеку), first_setup (запросы первичной настройки, 16.1.1 — по IP).");

    private static readonly Counter<long> _accountDeletions = _meter.CreateCounter<long>(
        "account_deletions",
        description: "Удаление аккаунта по запросу человека (15.3): requested — запрошено; cancelled — отменено до срока; completed — аккаунт удалён; "
            + "blocked — удаление остановлено, человек последний админ приложения; error — не вышло (Keycloak или база), повторим на следующем круге.");

    private static readonly Counter<long> _firstSetup = _meter.CreateCounter<long>(
        "first_setup",
        description: "Первичная настройка (16.1.1): created — первый админ создан; closed — настройка закрыта (404); code_rejected — код не подошёл (неверный или лимит попыток); "
            + "invalid — запрос неверен по форме; contact_taken — почта или номер заняты; password_rejected — пароль не прошёл политику проекта; error — не вышло (Keycloak или база).");

    private static readonly Counter<long> _projectApps = _meter.CreateCounter<long>(
        "project_apps",
        description: "Приложения проекта из админки (16.1.2): action — create (создать) или web (сменить адреса возврата); result — ok, invalid (значение не принято), exists (код занят), not_found, error "
            + "(Keycloak недоступен или сервису не выдана роль manage-apps).");

    private static readonly Counter<long> _externalLoginSettings = _meter.CreateCounter<long>(
        "external_login_settings",
        description: "Настройка внешнего входа из админки (18.1): provider — yandex (unknown — такого провайдера нет); result — ok, invalid (значение не принято), not_found, exists "
            + "(провайдера создал другой запрос), error (Keycloak недоступен или сервису не выдана роль manage-external-login). Без Client ID и секрета.");

    private static readonly Counter<long> _externalLoginChecks = _meter.CreateCounter<long>(
        "external_login_checks",
        description: "Проверка подключения Госуслуг из админки (18.2): ok — все шаги прошли; failed — шаг провален (сервис подписи, подпись, сертификат); invalid — нет сохранённых настроек; "
            + "error — Keycloak недоступен или сервису не выдана роль manage-external-login. Без значений настроек.");

    private static readonly Counter<long> _retentionDeleted = _meter.CreateCounter<long>(
        "retention_deleted",
        description: "Удалено по сроку хранения (15.4): kind — audit (журнал действий), login_devices (устройства входа), invitations (приглашения в конечных статусах), "
            + "account_deletions (запросы на удаление аккаунта в конечных статусах). Только счёт строк, без персональных данных.");

    private static readonly Counter<long> _catalogCache = _meter.CreateCounter<long>(
        "catalog_cache",
        description: "Кэш каталога приложений (13.7): hit — взято из кэша; miss — прочитано из Keycloak; skipped — прочитано, но не запомнено (каталог менялся во время чтения); "
            + "invalidated — сообщение о сбросе кэша приложения обработано (изменение здесь или на другой реплике; на одно изменение здесь — два: своё и полученное по Redis).");

    private static readonly Counter<long> _outbox = _meter.CreateCounter<long>(
        "outbox_messages",
        description: "Очередь доставки событий (14.1): delivered — доставлено; retry — не вышло, повторим позже; dead — не вышло после последней попытки, остаётся в базе для разбора.");

    private static readonly Counter<long> _invitations = _meter.CreateCounter<long>(
        "invitations",
        description: "Приглашения сотрудников (14.7): created — создано (в том числе обновление ссылки «отправить заново»); accepted — принято, роль выдана; "
            + "expired — ссылку открыли или приняли после срока; revoked — отозвано админом. Без адресов и идентификаторов.");

    private static readonly Counter<long> _auditWriteFailed = _meter.CreateCounter<long>(
        "audit_write_failed", description: "Запись журнала и событий не удалась (база недоступна): действие выполнено, записи нет — смотрите журнал сервиса.");

    private static readonly Counter<long> _webhooks = _meter.CreateCounter<long>(
        "webhook_deliveries",
        description: "Доставка событий подписчикам (14.2): delivered — получатель ответил 2xx; failed — не вышло (будет повтор); skipped — подписку выключили или удалили, пока событие ждало. "
            + "Ни адресов подписчиков, ни их названий в метках нет.");

    private static readonly Counter<long> _eventsNotQueued = _meter.CreateCounter<long>(
        "events_not_queued", description: "События пользователя не удалось положить в очередь доставки (база недоступна): действие выполнено, подписчики о нём не узнают.");

    private static readonly Counter<long> _keycloakEventsPolled = _meter.CreateCounter<long>(
        "keycloak_events_polled",
        description: "Опрос событий Keycloak (создан, удалён, сменил почту): ok — круг прошёл; error — Keycloak или база не ответили, круг повторится; "
            + "new — найдено нового события для подписчиков.");

    private static readonly Counter<long> _dataExports = _meter.CreateCounter<long>(
        "data_exports",
        description: "Выгрузки данных человека из кабинета (15.2): ok — файл отдан; error — собрать не удалось (сервер входа или база недоступны). Без идентификаторов людей.");

    private static readonly Counter<long> _supportActions = _meter.CreateCounter<long>(
        "support_actions",
        description: "Действия поддержки в админке за человека (16.2, 16.3): action — phone_change (смена номера), external_unlink (отвязка внешнего входа); "
            + "result — ok (сделано), refused (правило не позволило: нет права, свой аккаунт, номер занят, последний способ входа…), error (сервер входа или база не ответили). "
            + "Ни номеров, ни идентификаторов людей в метках нет.");

    private static readonly Counter<long> _supportNotices = _meter.CreateCounter<long>(
        "support_notices",
        description: "Письма человеку о действии поддержки (16.2, 16.3): email — письмо ушло; sms — почты нет, ушла SMS (только при отвязке входа); no_email — нет подтверждённой почты (при отвязке — и номера), письма нет (запись в журнале есть); "
            + "failed — письмо не ушло (сервер входа или почта недоступны). Действие при этом выполнено.");

    private static readonly Counter<long> _newDeviceNotices = _meter.CreateCounter<long>(
        "new_device_notices",
        description: "Уведомления о входе с нового устройства (17.2): sent — письмо или SMS ушло; no_channel — писать некуда (нет подтверждённой почты и номера, или почты нет и бюджет SMS исчерпан); "
            + "disabled_by_user — человек выключил уведомления; throttled — за сутки уже отправлено максимум (Notifications:NewDeviceMaxPerDay); failed — не вышло (сервер входа, почта или база недоступны). "
            + "Вход при любом исходе состоялся. Адресов, номеров и идентификаторов в метках нет.");

    private static readonly Histogram<double> _keycloakDuration = _meter.CreateHistogram<double>(
        "keycloak_request_duration_seconds", unit: "s", description: "Время ответа Keycloak на запросы сервиса.");

    /// <summary>Запрос к Keycloak закончился: куда, чем и за сколько секунд.</summary>
    public static void KeycloakRequested(string target, string outcome, double seconds)
    {
        _keycloakRequests.Add(1, new KeyValuePair<string, object?>("target", target), new KeyValuePair<string, object?>("outcome", outcome));
        _keycloakDuration.Record(seconds, new KeyValuePair<string, object?>("target", target));
    }

    /// <summary>
    /// Создаёт ряды всех известных значений меток со значением 0. Ряд, появившийся сразу со значением 1, Prometheus не видит как
    /// приращение: первый сбой (ошибка Redis, отказ Keycloak) пропал бы из <c>increase()</c> и оповещений. Вызывается при старте
    /// моста метрик.
    /// </summary>
    public static void Seed()
    {
        _loginsStarted.Add(0);
        foreach (string result in new[] { "success", "state_lost", "denied", "invalid", "exchange_rejected", "exchange_error" })
        {
            _logins.Add(0, Result(result));
        }

        foreach (string result in new[] { "ok", "no_session", "rejected", "error" })
        {
            _refreshes.Add(0, Result(result));
        }

        foreach (string result in new[] { "ok", "error" })
        {
            _logouts.Add(0, Result(result));
        }

        foreach (string result in new[] { "ok", "rejected" })
        {
            _backchannelLogouts.Add(0, Result(result));
        }

        foreach (string policy in new[] { "login", "refresh", "invite", "services", "services_anonymous", "data_export", "account_deletion" })
        {
            _rateLimited.Add(0, new KeyValuePair<string, object?>("policy", policy));
        }

        foreach (string result in new[] { "delivered", "retry", "dead" })
        {
            _outbox.Add(0, Result(result));
        }

        _auditWriteFailed.Add(0);
        _eventsNotQueued.Add(0);
        foreach (string result in new[] { "delivered", "failed", "skipped" })
        {
            _webhooks.Add(0, Result(result));
        }

        foreach (string result in new[] { "ok", "error", "new" })
        {
            _keycloakEventsPolled.Add(0, Result(result));
        }

        foreach (string result in new[] { "ok", "error" })
        {
            _dataExports.Add(0, Result(result));
        }

        foreach (string action in new[] { "phone_change", "external_unlink" })
        {
            foreach (string result in new[] { "ok", "refused", "error" })
            {
                _supportActions.Add(0, new KeyValuePair<string, object?>("action", action), Result(result));
            }
        }

        foreach (string result in new[] { "email", "sms", "no_email", "failed" })
        {
            _supportNotices.Add(0, Result(result));
        }

        foreach (string result in new[] { "sent", "no_channel", "disabled_by_user", "throttled", "failed" })
        {
            _newDeviceNotices.Add(0, Result(result));
        }

        foreach (string result in new[] { "created", "accepted", "expired", "revoked" })
        {
            _invitations.Add(0, Result(result));
        }

        foreach (string result in new[] { "requested", "cancelled", "completed", "blocked", "error" })
        {
            _accountDeletions.Add(0, Result(result));
        }

        foreach (string action in new[] { "create", "web" })
        {
            foreach (string result in new[] { "ok", "invalid", "exists", "not_found", "error" })
            {
                _projectApps.Add(0, new KeyValuePair<string, object?>("action", action), Result(result));
            }
        }

        foreach (string result in new[] { "ok", "failed", "invalid", "error" })
        {
            _externalLoginChecks.Add(0, Result(result));
        }

        foreach (string provider in new[] { "yandex", "esia", "unknown" })
        {
            foreach (string result in new[] { "ok", "invalid", "not_found", "exists", "error" })
            {
                _externalLoginSettings.Add(0, new KeyValuePair<string, object?>("provider", provider), Result(result));
            }
        }

        foreach (string result in new[] { "created", "closed", "code_rejected", "invalid", "contact_taken", "password_rejected", "error" })
        {
            _firstSetup.Add(0, Result(result));
        }

        foreach (string kind in new[] { "audit", "login_devices", "invitations", "account_deletions" })
        {
            _retentionDeleted.Add(0, new KeyValuePair<string, object?>("kind", kind));
        }

        foreach (string result in new[] { "hit", "miss", "skipped", "invalidated" })
        {
            _catalogCache.Add(0, Result(result));
        }

        foreach (string target in new[] { "token", "logout", "keys", "registration", "admin", "other" })
        {
            foreach (string outcome in new[] { "2xx", "3xx", "4xx", "5xx", "error" })
            {
                _keycloakRequests.Add(0, new KeyValuePair<string, object?>("target", target), new KeyValuePair<string, object?>("outcome", outcome));
            }
        }
    }

    public static void RetentionDeleted(string kind, int count) => _retentionDeleted.Add(count, new KeyValuePair<string, object?>("kind", kind));

    /// <summary>Действие поддержки закончилось: action — phone_change или external_unlink; result — ok, partial (сделано, но сессии завершить не удалось), refused или error.</summary>
    public static void SupportAction(string action, string result) =>
        _supportActions.Add(1, new KeyValuePair<string, object?>("action", action), Result(result));

    /// <summary>Письмо человеку о действии поддержки: email, sms, no_email или failed.</summary>
    public static void SupportNotice(string result) => _supportNotices.Add(1, Result(result));

    /// <summary>Итог уведомления о входе с нового устройства: sent, no_channel, disabled_by_user, throttled или failed.</summary>
    public static void NewDeviceNotice(string result) => _newDeviceNotices.Add(1, Result(result));

    public static void DataExported(bool success) => _dataExports.Add(1, Result(success ? "ok" : "error"));

    public static void RateLimited(string policy) => _rateLimited.Add(1, new KeyValuePair<string, object?>("policy", policy));

    public static void CatalogCache(string result) => _catalogCache.Add(1, Result(result));

    public static void OutboxResult(string result) => _outbox.Add(1, Result(result));

    public static void WebhookResult(string result) => _webhooks.Add(1, Result(result));

    public static void EventsNotQueued() => _eventsNotQueued.Add(1);

    public static void KeycloakEventsPolled(string result, int count = 1) => _keycloakEventsPolled.Add(count, Result(result));
    public static void InvitationResult(string result) => _invitations.Add(1, Result(result));

    public static void AccountDeletionResult(string result) => _accountDeletions.Add(1, Result(result));

    /// <summary>Итог действия с приложением проекта (16.1.2): action — create или web. Только метки: ни кодов, ни адресов.</summary>
    public static void ProjectAppResult(string action, string result) =>
        _projectApps.Add(1, new KeyValuePair<string, object?>("action", action), Result(result));

    /// <summary>Итог настройки внешнего входа (18.1): provider — yandex или unknown. Только метки: ни Client ID, ни секрета.</summary>
    public static void ExternalLoginResult(string provider, string result) =>
        _externalLoginSettings.Add(1, new KeyValuePair<string, object?>("provider", provider), Result(result));

    /// <summary>Итог проверки подключения Госуслуг (18.2): ok, failed, invalid, error.</summary>
    public static void ExternalLoginCheckResult(string result) => _externalLoginChecks.Add(1, Result(result));

    /// <summary>Итог запроса первичной настройки (16.1.1). Только метка итога: ни кода, ни почты, ни пароля.</summary>
    public static void FirstSetupResult(string result) => _firstSetup.Add(1, Result(result));

    public static void AuditWriteFailed() => _auditWriteFailed.Add(1);

    public static void LoginStarted() => _loginsStarted.Add(1);

    public static void LoginFinished(string result) => _logins.Add(1, Result(result));

    public static void Refreshed(string result) => _refreshes.Add(1, Result(result));

    public static void LoggedOut(bool success) => _logouts.Add(1, Result(success ? "ok" : "error"));

    public static void BackchannelLoggedOut(bool success) => _backchannelLogouts.Add(1, Result(success ? "ok" : "rejected"));

    private static KeyValuePair<string, object?> Result(string result) => new("result", result);
}
