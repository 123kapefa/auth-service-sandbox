namespace AuthService.Domain.Events;

/// <summary>
/// Что сервис уже взял из событий Keycloak (14.2): создание, удаление пользователя, смена почты происходят в Keycloak, а не через сервис, и сервис узнаёт о них,
/// опрашивая журнал событий Keycloak. Отпечаток события (<see cref="Fingerprint"/>) не даёт взять одно и то же событие дважды при перекрывающихся опросах.
/// </summary>
public sealed class ProcessedExternalEvent
{
    public const int MAX_FINGERPRINT_LENGTH = 200;

    private ProcessedExternalEvent()
    {
    }

    public string Fingerprint { get; private set; } = string.Empty;

    public DateTimeOffset OccurredAt { get; private set; }

    public static ProcessedExternalEvent Create(string fingerprint, DateTimeOffset occurredAt) =>
        new() { Fingerprint = fingerprint, OccurredAt = occurredAt };
}

/// <summary>Позиция опроса источника событий: до какого времени всё взято (следующий опрос читает чуть раньше, с запасом на перекрытие).</summary>
public sealed class ExternalEventCursor
{
    public const string KEYCLOAK = "keycloak";

    private ExternalEventCursor()
    {
    }

    public string Source { get; private set; } = string.Empty;

    public DateTimeOffset ReadUntil { get; private set; }

    public static ExternalEventCursor Create(string source, DateTimeOffset readUntil) => new() { Source = source, ReadUntil = readUntil };

    public void MoveTo(DateTimeOffset readUntil) => ReadUntil = readUntil;
}
