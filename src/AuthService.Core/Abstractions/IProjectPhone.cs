using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.Core.Abstractions;

/// <summary>
/// Поле номера проекта на сервере входа (плагин Keycloak platform-phone): страна по умолчанию. Хранится в атрибуте realm; страница
/// входа читает её вместе с оформлением. Разрешённые страны — страны кодов проекта (IProjectCodes), плагин собирает их сам.
/// </summary>
public interface IProjectPhone
{
    Task<Result<ProjectPhoneSettings, Error>> GetAsync(CancellationToken cancellationToken);

    /// <summary>Сохранить страну по умолчанию (ISO); возвращает то, что действует теперь.</summary>
    Task<Result<ProjectPhoneSettings, Error>> SetAsync(string defaultCountry, CancellationToken cancellationToken);
}

/// <summary>Настройки поля номера: выбранная страна, страны проекта (по кодам) и вся таблица.</summary>
public sealed record ProjectPhoneSettings(
    string DefaultCountry,
    IReadOnlyList<ProjectPhoneCountry> Countries,
    IReadOnlyList<ProjectPhoneCountry> Catalog);

/// <summary>Страна: ISO, название, код набора.</summary>
public sealed record ProjectPhoneCountry(string Code, string Name, string Dial);

public static class ProjectPhoneErrors
{
    /// <summary>Плагин ответил 401/403: у служебной учётки нет роли manage-sign-in.</summary>
    public static Error NotPermitted() =>
        Error.Failure("phone.not_permitted", "Сервису входа не выдано право на настройки поля номера проекта (роль manage-sign-in в Keycloak).");

    /// <summary>Плагин ответил 404 без тела: в Keycloak нет плагина поля номера (старый образ).</summary>
    public static Error NotInstalled() =>
        Error.Failure("phone.not_installed", "Настройки поля номера недоступны: в Keycloak нет плагина platform-phone.");

    /// <summary>Плагин не принял настройки.</summary>
    public static Error Rejected(string message) =>
        Error.Validation("phone.invalid", message);
}
