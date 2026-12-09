using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.Core.Abstractions;

/// <summary>
/// Внешний вход проекта (Яндекс ID; плагин Keycloak platform-external-login, 18.1, ADR 0037): состояние провайдера и его сохранение. Плагин создаёт провайдера со сценариями
/// входа из шаблона и проверяет данные сам; сервису для этого хватает узкой роли manage-external-login, общие права на провайдеров ему не нужны. Секрет — только на запись.
/// </summary>
public interface IProjectExternalLogin
{
    Task<Result<ExternalLoginProvider, Error>> GetAsync(string alias, CancellationToken cancellationToken);

    /// <summary>Создать провайдера или изменить. Плагин не принял значения (нет секрета для включения, неверный формат) — Validation.</summary>
    Task<Result<ExternalLoginProvider, Error>> SaveAsync(string alias, SaveExternalLogin save, CancellationToken cancellationToken);
}

/// <summary>Состояние провайдера. Секрета здесь нет: только «задан», последние знаки и дата.</summary>
public sealed record ExternalLoginProvider(
    string Alias,
    bool Configured,
    bool Enabled,
    string? ClientId,
    bool SecretSet,
    string? SecretHint,
    DateTimeOffset? SecretUpdatedAt,
    string CallbackUrl);

/// <summary>Что сохранить; null — не менять. Секрет передаётся как есть (без обрезки) и нигде не записывается.</summary>
public sealed record SaveExternalLogin(string? ClientId, string? ClientSecret, bool? Enabled);

/// <summary>Правила, которые сервис проверяет заранее; полные — у плагина (ExternalLoginRules).</summary>
public static class ExternalLoginRules
{
    /// <summary>Провайдеры, которые можно настроить из админки (Госуслуги — 18.2).</summary>
    public static readonly IReadOnlyList<string> PROVIDERS = ["yandex"];

    public const string CLIENT_ID_PATTERN = "^[A-Za-z0-9._-]+\\z";
    public const int CLIENT_ID_MAX_LENGTH = 100;
    public const int SECRET_MIN_LENGTH = 16;
    public const int SECRET_MAX_LENGTH = 200;

    /// <summary>Секрет — печатные знаки ASCII без пробелов.</summary>
    public const string SECRET_PATTERN = "^[\\x21-\\x7E]+\\z";
}

public static class ExternalLoginErrors
{
    /// <summary>Плагин ответил 401/403: у служебной учётки нет роли manage-external-login.</summary>
    public static Error NotPermitted() =>
        Error.Failure("externalLogin.not_permitted", "Сервису входа не выдано право настраивать внешний вход (роль manage-external-login в Keycloak).");

    /// <summary>Плагин ответил 404 без пояснения: в Keycloak нет плагина platform-external-login (старый образ).</summary>
    public static Error NotInstalled() =>
        Error.Failure("externalLogin.not_installed", "Настройка внешнего входа недоступна: в Keycloak нет плагина platform-external-login.");

    /// <summary>Плагин ответил 500 not_configured: в проекте нет сценариев внешнего входа (миграции не применены).</summary>
    public static Error NotConfigured() =>
        Error.Failure("externalLogin.not_configured", "Проект не готов к настройке внешнего входа: примените миграции настроек (realm-migrator).");

    /// <summary>Такого провайдера нельзя настроить из админки.</summary>
    public static Error UnknownProvider() =>
        Error.NotFound("externalLogin.unknown_provider", "Такого провайдера внешнего входа нет.");

    /// <summary>Провайдера только что создал другой запрос.</summary>
    public static Error Exists() =>
        Error.Conflict("externalLogin.exists", "Провайдер только что создан другим запросом: повторите.");

    /// <summary>Плагин не принял значение (нет секрета для включения, неверный формат).</summary>
    public static Error Rejected(string message, string? field) =>
        Error.Validation("externalLogin.invalid", message, field);
}
