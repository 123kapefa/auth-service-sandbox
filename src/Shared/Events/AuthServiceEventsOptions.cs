namespace AuthService.Events;

/// <summary>Настройки приёма событий, секция <c>AuthServiceEvents</c>.</summary>
public sealed class AuthServiceEventsOptions
{
    public const string SECTION_NAME = "AuthServiceEvents";

    /// <summary>Ключ подписки (<c>whsec_…</c>), которым сервис подписывает события. Обязателен.</summary>
    public string SigningSecret { get; set; } = string.Empty;

    /// <summary>Предыдущий ключ на время перевыпуска: пока сервис и получатель переходят на новый, принимаются оба.</summary>
    public string? PreviousSigningSecret { get; set; }

    /// <summary>Адрес приёма, который указан в подписке.</summary>
    public string Path { get; set; } = "/auth/events";

    /// <summary>Насколько время в подписи может отличаться от текущего (секунды). Запись старше отсекается как повтор перехваченного запроса.</summary>
    public int ToleranceSeconds { get; set; } = 300;

    /// <summary>Сколько помнить уже обработанные id событий (минуты): не меньше срока, за который сервис может повторять доставку.</summary>
    public int DeduplicationMinutes { get; set; } = 1440;

    /// <summary>Предел размера тела (байты).</summary>
    public int MaxBodyBytes { get; set; } = 65536;
}
