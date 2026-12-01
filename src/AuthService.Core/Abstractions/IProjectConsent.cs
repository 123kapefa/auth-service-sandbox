using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.Core.Abstractions;

/// <summary>
/// Согласие на обработку персональных данных (152-ФЗ) на сервере входа (плагин Keycloak): настройки проекта — включено ли,
/// версия документа, ссылка и текст. Хранятся в атрибутах realm; плагин спрашивает согласие при входе, если версия
/// согласия человека не совпадает с текущей.
/// </summary>
public interface IProjectConsent
{
    Task<Result<ProjectConsentSettings, Error>> GetAsync(CancellationToken cancellationToken);

    /// <summary>Сохранить; возвращает то, что действует теперь.</summary>
    Task<Result<ProjectConsentSettings, Error>> SetAsync(ProjectConsentSettings settings, CancellationToken cancellationToken);
}

/// <summary>Настройки согласия проекта.</summary>
/// <param name="Enabled">Спрашивать ли согласие при входе.</param>
/// <param name="Version">Версия документа: смена версии заставляет всех согласиться заново.</param>
/// <param name="Url">Ссылка (https) на документ.</param>
/// <param name="Text">Короткий текст согласия под галочкой; необязателен.</param>
public sealed record ProjectConsentSettings(bool Enabled, string Version, string Url, string? Text);

/// <summary>Правила согласия — те же, что проверяет плагин Keycloak.</summary>
public static class ConsentRules
{
    public const int VERSION_MAX = 64;
    public const int URL_MAX = 2000;
    public const int TEXT_MAX = 2000;

    /// <summary>Значение детали custom_required_action у событий согласия.</summary>
    public const string ACTION = "platform-consent";

    /// <summary>Деталь события согласия: версия, на которую согласился.</summary>
    public const string DETAIL_VERSION = "consent_version";

    /// <summary>Деталь события согласия: способ входа.</summary>
    public const string DETAIL_CHANNEL = "consent_channel";

    /// <summary>Деталь события: человек отказался от согласия.</summary>
    public const string DETAIL_DECLINED = "consent_declined";

    /// <summary>Деталь события: какое действие выполнялось.</summary>
    public const string DETAIL_ACTION = "custom_required_action";
}

public static class ProjectConsentErrors
{
    /// <summary>Плагин ответил 401/403: у служебной учётки нет роли manage-sign-in.</summary>
    public static Error NotPermitted() =>
        Error.Failure("consent.not_permitted", "Сервису входа не выдано право на настройки согласия проекта (роль manage-sign-in в Keycloak).");

    /// <summary>Плагин ответил 404 без тела: в Keycloak нет плагина согласия (старый образ).</summary>
    public static Error NotInstalled() =>
        Error.Failure("consent.not_installed", "Настройки согласия недоступны: в Keycloak нет плагина platform-consent.");

    /// <summary>Плагин не принял настройки.</summary>
    public static Error Rejected(string message) =>
        Error.Validation("consent.invalid", message);
}
