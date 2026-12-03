using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.Core.Abstractions;

/// <summary>
/// Требование второго фактора для ролей с правами управления (17.1) на сервере входа (плагин Keycloak). Хранится в атрибуте realm
/// <c>platform.mfa.admin-required</c>; плагин применяет его со следующего входа: человек, у которого в приложении проекта есть роль с
/// привилегированным правом (<c>users.roles.manage</c>, <c>roles.manage</c>), без приложения-аутентификатора или ключа доступа вход
/// не завершает — сначала настраивает фактор. По умолчанию выключено.
/// </summary>
public interface IProjectAdminSecondFactor
{
    Task<Result<AdminSecondFactorSettings, Error>> GetAsync(CancellationToken cancellationToken);

    /// <summary>Сохранить; возвращает то, что действует теперь.</summary>
    Task<Result<AdminSecondFactorSettings, Error>> SetAsync(AdminSecondFactorSettings settings, CancellationToken cancellationToken);
}

/// <summary>Настройка проекта.</summary>
/// <param name="Enabled">Требовать второй фактор у ролей с правами управления.</param>
public sealed record AdminSecondFactorSettings(bool Enabled);

public static class AdminSecondFactorErrors
{
    /// <summary>Плагин ответил 401/403: у служебной учётки нет роли manage-sign-in.</summary>
    public static Error NotPermitted() =>
        Error.Failure("second_factor_settings.not_permitted", "Сервису входа не выдано право на настройки входа проекта (роль manage-sign-in в Keycloak).");

    /// <summary>Плагин ответил 404 без тела: в Keycloak нет плагина (старый образ).</summary>
    public static Error NotInstalled() =>
        Error.Failure("second_factor_settings.not_installed", "Настройка второго фактора недоступна: в Keycloak нет плагина platform-admin-mfa.");

    /// <summary>Включить требование хочет человек без собственного второго фактора: он сам не смог бы войти после включения.</summary>
    public static Error CallerUnprotected() =>
        Error.Validation("second_factor.caller_unprotected", "Сначала настройте второй фактор себе: приложение-аутентификатор или ключ доступа (раздел «Настройки входа»).");

    /// <summary>Плагин не принял настройку.</summary>
    public static Error Rejected(string message) =>
        Error.Validation("second_factor_settings.invalid", message);
}
