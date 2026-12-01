using System.Text.Json;

namespace AuthService.Events;

/// <summary>Типы событий сервиса входа: имена — часть контракта (как в самом сервисе), переименовывать нельзя.</summary>
public static class AuthEventTypes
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
}

/// <summary>
/// Принятое событие. <see cref="Id"/> один на все повторы доставки одного события; <see cref="Data"/> — содержимое, зависящее от типа
/// (например, у <c>user.blocked</c> — <c>reason</c>).
/// </summary>
/// <param name="Id">Id события.</param>
/// <param name="Type">Тип, например <c>user.blocked</c>.</param>
/// <param name="OccurredAt">Когда произошло.</param>
/// <param name="UserId">Пользователь, с которым это случилось.</param>
/// <param name="App">Приложение; null — аккаунт целиком.</param>
/// <param name="Data">Данные события; если их нет — значение по умолчанию (ValueKind = Undefined).</param>
/// <param name="Attempt">Номер попытки доставки (из заголовка), 1 — первая.</param>
public sealed record AuthServiceEvent(string Id, string Type, DateTimeOffset OccurredAt, Guid UserId, string? App, JsonElement Data, int Attempt);
