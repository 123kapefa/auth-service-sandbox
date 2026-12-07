namespace PlatformAuth;

/// <summary>
/// Право, которое объявляет код сервиса: имя (его проверяет RequirePermissions) и описание для админки.
/// Сервис входа заводит такие права в Keycloak как роли клиента приложения (source=code).
/// </summary>
/// <param name="Name">Имя права.</param>
/// <param name="Description">Описание для админки.</param>
/// <param name="StepUp">Подтверждение действия (step-up), которое право требует по коду: «recent» и т. п.; null — не требует.</param>
public sealed record PermissionDefinition(string Name, string Description, string? StepUp = null);
