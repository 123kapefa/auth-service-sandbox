namespace AuthService.Core.Features.Outbox;

/// <summary>Секция Outbox: как часто смотреть очередь, сколько брать за раз, как повторять и сколько хранить доставленное (14.1).</summary>
public sealed class OutboxOptions
{
    public const string SECTION_NAME = "Outbox";

    /// <summary>Как часто, секунды, смотреть очередь, если она пуста.</summary>
    public int PollSeconds { get; init; } = 2;

    /// <summary>Сколько сообщений брать за раз.</summary>
    public int BatchSize { get; init; } = 50;

    /// <summary>Сколько секунд сообщение держит взявший его экземпляр: упал — по истечении возьмёт другой.</summary>
    public int LeaseSeconds { get; init; } = 60;

    /// <summary>После стольких неудачных попыток сообщение признаётся недоставляемым (остаётся в базе, порядок не ждёт).</summary>
    public int MaxAttempts { get; init; } = 30;

    /// <summary>Пауза после первой неудачи, секунды; дальше удваивается до <see cref="MaxBackoffSeconds"/>.</summary>
    public int InitialBackoffSeconds { get; init; } = 5;

    public int MaxBackoffSeconds { get; init; } = 3600;

    /// <summary>Сколько дней хранить доставленные сообщения.</summary>
    public int RetentionDays { get; init; } = 7;

    /// <summary>Сколько дней хранить «мёртвые» сообщения (недоставляемые): в них содержимое событий о людях, бессрочно хранить нельзя; разобрать нужно раньше.</summary>
    public int DeadRetentionDays { get; init; } = 90;
}
