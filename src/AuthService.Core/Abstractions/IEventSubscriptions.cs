using AuthService.Domain.Events;

namespace AuthService.Core.Abstractions;

/// <summary>Подписки сервисов проекта на события (auth.event_subscriptions, 14.2).</summary>
public interface IEventSubscriptionStore
{
    Task<IReadOnlyList<EventSubscription>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Только включённые: по ним при записи события раскладываются по очереди доставки.</summary>
    Task<IReadOnlyList<EventSubscription>> ListEnabledAsync(CancellationToken cancellationToken);

    Task<EventSubscription?> FindAsync(Guid id, CancellationToken cancellationToken);

    Task AddAsync(EventSubscription subscription, CancellationToken cancellationToken);

    /// <summary>Сохранить изменения уже прочитанной подписки.</summary>
    Task SaveAsync(EventSubscription subscription, CancellationToken cancellationToken);

    Task RemoveAsync(EventSubscription subscription, CancellationToken cancellationToken);

    /// <summary>Итог попытки доставки: для админки (когда последний раз получилось и не получилось). Подписки уже нет — ничего не делает.</summary>
    Task RecordDeliveryAsync(Guid id, string? error, DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>
/// Что сервис уже взял из событий Keycloak (создание, удаление пользователя, смена почты происходят в Keycloak): позиция опроса и отпечатки взятых событий.
/// Событие и его доставка записываются одной транзакцией — повторный опрос не создаёт второго.
/// </summary>
public interface IExternalEventStore
{
    Task<DateTimeOffset?> GetCursorAsync(string source, CancellationToken cancellationToken);

    Task SetCursorAsync(string source, DateTimeOffset position, CancellationToken cancellationToken);

    /// <summary>
    /// Запомнить событие источника и положить его доставки в очередь (одна транзакция). false — событие с таким отпечатком уже взято раньше, ничего не записано.
    /// <paramref name="events"/> может быть пустым: событие учтено, но подписчиков на него нет.
    /// </summary>
    Task<bool> RecordAsync(string fingerprint, DateTimeOffset occurredAt, IReadOnlyList<OutboxEvent> events, CancellationToken cancellationToken);

    /// <summary>Забыть отпечатки старше срока (опрос больше не читает так далеко назад); возвращает, сколько удалено.</summary>
    Task<int> PurgeAsync(DateTimeOffset before, CancellationToken cancellationToken);
}

/// <summary>Результат отправки вебхука: код ответа получателя. Что не 2xx — сбой доставки.</summary>
public interface IWebhookSender
{
    /// <summary>
    /// Отправить POST. Бросает <see cref="WebhookDeliveryException"/>, если получатель недоступен, ответил не 2xx, адрес запрещён политикой или ответ слишком велик.
    /// Сообщение исключения не содержит адреса и ключа: оно попадает в журнал и в админку.
    /// </summary>
    Task SendAsync(Uri url, string body, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken);
}

/// <summary>Вебхук не доставлен; текст — для разбора (без адреса и секретов).</summary>
public sealed class WebhookDeliveryException : InvalidOperationException
{
    public WebhookDeliveryException()
    {
    }

    public WebhookDeliveryException(string message)
        : base(message)
    {
    }

    public WebhookDeliveryException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
