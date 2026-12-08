using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.Core.Abstractions;

/// <summary>
/// Приложения проекта на сервере входа (плагин Keycloak platform-apps, 16.1.2, ADR 0036): список, создание и смена адресов возврата.
/// Плагин создаёт приложение целиком — клиент с ролями, область токена и клиент входа — и откатывает всё при сбое; сервису
/// для этого хватает узкой роли manage-apps, общие права на клиентов ему не нужны.
/// </summary>
public interface IProjectApps
{
    Task<Result<IReadOnlyList<ProjectApp>, Error>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Создать приложение. Код занят — Conflict (projectApps.exists); плагин не принял значения — Validation.</summary>
    Task<Result<ProjectApp, Error>> CreateAsync(NewProjectApp app, CancellationToken cancellationToken);

    /// <summary>Заменить адреса возврата целиком. Нет такого приложения — IdentityProviderErrors.AppNotFound.</summary>
    Task<Result<ProjectApp, Error>> SetWebUrlsAsync(string code, IReadOnlyList<string> webUrls, CancellationToken cancellationToken);
}

/// <summary>Приложение проекта.</summary>
/// <param name="Code">Код (clientId приложения с ролями).</param>
/// <param name="Name">Название.</param>
/// <param name="WebUrls">Адреса, откуда приложение открывает вход и куда возвращает после него (источники: схема и хост).</param>
/// <param name="DefaultRole">Роль по умолчанию всего проекта (её получают все люди проекта); null — нет.</param>
public sealed record ProjectApp(string Code, string Name, IReadOnlyList<string> WebUrls, string? DefaultRole);

/// <summary>Новое приложение.</summary>
public sealed record NewProjectApp(string Code, string Name, string? DefaultRole, IReadOnlyList<string> WebUrls);

/// <summary>Правила, которые сервис проверяет заранее; полные — у плагина (AppRules), он же отсекает зарезервированные коды и опасные адреса.</summary>
public static class ProjectAppRules
{
    public const string CODE_PATTERN = "^[a-z][a-z0-9-]{0,38}[a-z0-9]\\z"; // \z, не $: «$» пропускает хвостовой перевод строки
    public const int NAME_MAX_LENGTH = 100;
    public const int ROLE_MAX_LENGTH = 63;
    public const int WEB_URLS_MAX = 5;
    public const int WEB_URL_MAX_LENGTH = 200;
}

public static class ProjectAppsErrors
{
    /// <summary>Плагин ответил 401/403: у служебной учётки нет роли manage-apps.</summary>
    public static Error NotPermitted() =>
        Error.Failure("projectApps.not_permitted", "Сервису входа не выдано право создавать приложения (роль manage-apps в Keycloak).");

    /// <summary>Плагин ответил 404 без пояснения: в Keycloak нет плагина platform-apps (старый образ).</summary>
    public static Error NotInstalled() =>
        Error.Failure("projectApps.not_installed", "Создание приложений недоступно: в Keycloak нет плагина platform-apps.");

    /// <summary>Плагин ответил 500 not_configured: в проекте не настроено разрешение на клиентов приложений (миграции не применены).</summary>
    public static Error NotConfigured() =>
        Error.Failure("projectApps.not_configured", "Проект не готов к созданию приложений: примените миграции настроек (realm-migrator).");

    /// <summary>Приложение с таким кодом (или клиент с таким именем) уже есть.</summary>
    public static Error Exists() =>
        Error.Conflict("projectApps.exists", "Приложение или клиент с таким кодом уже есть.", "code");

    /// <summary>Плагин не принял значение (зарезервированный код, опасный адрес…).</summary>
    public static Error Rejected(string message, string? field) =>
        Error.Validation("projectApps.invalid", message, field);
}
