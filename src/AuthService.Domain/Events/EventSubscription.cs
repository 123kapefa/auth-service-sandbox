namespace AuthService.Domain.Events;

/// <summary>
/// Подписка сервиса проекта на события пользователя и доступа (14.2): куда слать (адрес вебхука), какие события (типы; пусто — все) и по какому
/// приложению (пусто — по всем). У подписки свой ключ подписи: сервис проверяет по нему подпись HMAC каждого события. Ключ показывается один раз
/// (при создании и перевыпуске), хранится зашифрованным.
/// </summary>
public sealed class EventSubscription
{
    public const int MAX_NAME_LENGTH = 100;
    public const int MAX_URL_LENGTH = 2000;
    public const int MAX_APP_LENGTH = 255;
    public const int MAX_ERROR_LENGTH = 500;

    private EventSubscription()
    {
    }

    public Guid Id { get; private set; }

    /// <summary>Название для админки: «Уведомления: профили».</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>Адрес вебхука: https в бою (http — только по настройке стенда).</summary>
    public string Url { get; private set; } = string.Empty;

    /// <summary>Какие типы событий слать; пусто — все.</summary>
    public IReadOnlyList<string> EventTypes { get; private set; } = [];

    /// <summary>События только этого приложения (clientId); null — всех.</summary>
    public string? App { get; private set; }

    public bool Enabled { get; private set; }

    /// <summary>Ключ подписи, зашифрованный (DataProtection): им сервис входа подписывает события.</summary>
    public string ProtectedSecret { get; private set; } = string.Empty;

    /// <summary>Номер ключа: растёт при каждом перевыпуске; получатель видит его в заголовке и знает, каким ключом подписано.</summary>
    public int SecretVersion { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? LastSuccessAt { get; private set; }

    public DateTimeOffset? LastFailureAt { get; private set; }

    /// <summary>Причина последнего сбоя доставки (без адресов и ключей): для админки.</summary>
    public string? LastError { get; private set; }

    public static EventSubscription Create(
        string name, string url, IEnumerable<string> eventTypes, string? app, string protectedSecret, DateTimeOffset now, Guid? createdBy) =>
        new()
        {
            Id = Guid.CreateVersion7(now),
            Name = name,
            Url = url,
            EventTypes = [.. eventTypes],
            App = string.IsNullOrWhiteSpace(app) ? null : app,
            Enabled = true,
            ProtectedSecret = protectedSecret,
            SecretVersion = 1,
            CreatedAt = now,
            CreatedBy = createdBy,
            UpdatedAt = now,
        };

    public void Update(string name, string url, IEnumerable<string> eventTypes, string? app, bool enabled, DateTimeOffset now)
    {
        Name = name;
        Url = url;
        EventTypes = [.. eventTypes];
        App = string.IsNullOrWhiteSpace(app) ? null : app;
        Enabled = enabled;
        UpdatedAt = now;
    }

    public void RotateSecret(string protectedSecret, DateTimeOffset now)
    {
        ProtectedSecret = protectedSecret;
        SecretVersion++;
        UpdatedAt = now;
    }

    public void Delivered(DateTimeOffset now)
    {
        LastSuccessAt = now;
        LastError = null;
    }

    public void Failed(string error, DateTimeOffset now)
    {
        LastFailureAt = now;
        LastError = error.Length <= MAX_ERROR_LENGTH ? error : error[..MAX_ERROR_LENGTH];
    }

    /// <summary>
    /// Подходит ли подписке событие такого типа и приложения. Событие без приложения (аккаунт целиком: заблокирован, удалён, сменил телефон)
    /// касается всех приложений и приходит и подписке, ограниченной одним приложением.
    /// </summary>
    public bool Matches(string eventType, string? app) =>
        Enabled
        && (EventTypes.Count == 0 || EventTypes.Contains(eventType, StringComparer.Ordinal))
        && (App is null || app is null || string.Equals(App, app, StringComparison.Ordinal));
}
