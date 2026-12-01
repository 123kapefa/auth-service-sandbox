namespace AuthService.Domain.Outbox;

/// <summary>
/// Сообщение в очереди доставки (outbox, 14.1): событие, записанное в одной транзакции с записью журнала и доставленное потом, с повторами.
/// После записи в очередь сообщение не теряется при сбое доставки, недоступном Keycloak или перезапуске сервиса: оно лежит в базе, пока его не доставят
/// (само действие в Keycloak выполняется отдельно и в эту транзакцию не входит: сбой базы между ними оставляет действие без события).
/// <para>
/// Порядок: сообщения с одним ключом (<see cref="Key"/>: пользователь, приложение) доставляются строго по возрасту — следующее ждёт, пока доставлено
/// или признано «мёртвым» предыдущее (в том числе пока предыдущее ждёт паузы после сбоя: до часа между попытками, до суток всего). Доставка «хотя бы раз»: после сбоя сообщение приходит повторно с тем же <see cref="Id"/> — получатель по нему отбрасывает повтор.
/// </para>
/// </summary>
public sealed class OutboxMessage
{
    public const int MAX_TYPE_LENGTH = 100;
    public const int MAX_KEY_LENGTH = 255;
    public const int MAX_ERROR_LENGTH = 1000;

    private OutboxMessage()
    {
    }

    /// <summary>Идентификатор события: GUID v7, один и тот же при каждой повторной доставке (по нему получатель отбрасывает повторы).</summary>
    public Guid Id { get; private set; }

    /// <summary>Порядковый номер в базе: сообщения с одним ключом доставляются по возрастанию.</summary>
    public long Sequence { get; private set; }

    /// <summary>Тип события (user.blocked, user.role_changed…).</summary>
    public string Type { get; private set; } = string.Empty;

    /// <summary>Ключ порядка: события одного ключа не обгоняют друг друга.</summary>
    public string Key { get; private set; } = string.Empty;

    /// <summary>Содержимое события — JSON.</summary>
    public string Payload { get; private set; } = "{}";

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Раньше этого времени доставку не пробуем (пауза после сбоя).</summary>
    public DateTimeOffset NextAttemptAt { get; private set; }

    /// <summary>Сообщение взято в работу до этого времени: другой экземпляр его не возьмёт; не успели (процесс упал) — по истечении возьмёт любой.</summary>
    public DateTimeOffset? LockedUntil { get; private set; }

    public int Attempts { get; private set; }

    public string? LastError { get; private set; }

    public DateTimeOffset? DeliveredAt { get; private set; }

    /// <summary>Сообщение признано недоставляемым после последней попытки: порядок больше не ждёт его, остаётся в базе для разбора.</summary>
    public DateTimeOffset? DeadAt { get; private set; }

    public static OutboxMessage Create(DateTimeOffset createdAt, string type, string key, string payloadJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(payloadJson);
        return new OutboxMessage
        {
            Id = Guid.CreateVersion7(createdAt),
            Type = type,
            Key = key,
            Payload = payloadJson,
            CreatedAt = createdAt,
            NextAttemptAt = createdAt,
        };
    }
}
