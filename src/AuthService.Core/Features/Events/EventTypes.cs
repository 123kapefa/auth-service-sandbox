namespace AuthService.Core.Features.Events;

/// <summary>
/// Типы событий пользователя и доступа (14.2), которые сервис рассылает подписчикам. Имя — часть контракта: сервисы-получатели
/// сравнивают его со строкой, поэтому переименовывать нельзя (новое поведение — новый тип).
/// </summary>
public static class EventTypes
{
    public const string USER_CREATED = "user.created";
    public const string USER_BLOCKED = "user.blocked";
    public const string USER_UNBLOCKED = "user.unblocked";
    public const string USER_DELETED = "user.deleted";
    public const string USER_PHONE_CHANGED = "user.phone_changed";
    public const string USER_EMAIL_CHANGED = "user.email_changed";
    public const string USER_ROLES_CHANGED = "user.roles_changed";
    public const string USER_APP_ACCESS_REVOKED = "user.app_access_revoked";
    public const string USER_APP_ACCESS_GRANTED = "user.app_access_granted";

    /// <summary>Все типы с описанием для админки и документации: тип → что произошло.</summary>
    public static readonly IReadOnlyDictionary<string, string> Catalog = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [USER_CREATED] = "Пользователь создан (регистрация, вход по коду, создание в консоли Keycloak).",
        [USER_BLOCKED] = "Пользователь заблокирован: войти и обновить токен он больше не может.",
        [USER_UNBLOCKED] = "Блокировка снята.",
        [USER_DELETED] = "Пользователь удалён.",
        [USER_PHONE_CHANGED] = "Пользователь сменил номер телефона.",
        [USER_EMAIL_CHANGED] = "Пользователь сменил почту.",
        [USER_ROLES_CHANGED] = "Роли пользователя в приложении изменились.",
        [USER_APP_ACCESS_REVOKED] = "Доступ к приложению закрыт.",
        [USER_APP_ACCESS_GRANTED] = "Доступ к приложению открыт.",
    };

    public static bool IsKnown(string type) => Catalog.ContainsKey(type);
}
