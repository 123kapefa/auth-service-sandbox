using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.Core.Abstractions;

/// <summary>
/// Проверка паролей по базам утечек на сервере входа (плагин Keycloak, политика паролей realm platformPwned): при установке и смене
/// пароля Keycloak отправляет в сервис проверки только первые 5 символов SHA-1 пароля (k-анонимность). Настройка проекта — включена ли
/// политика; по умолчанию включена.
/// </summary>
public interface IProjectPwnedPasswords
{
    Task<Result<ProjectPwnedPasswordsSettings, Error>> GetAsync(CancellationToken cancellationToken);

    /// <summary>Включить или выключить; возвращает то, что действует теперь.</summary>
    Task<Result<ProjectPwnedPasswordsSettings, Error>> SetAsync(bool enabled, CancellationToken cancellationToken);
}

/// <summary>Настройка проверки паролей по базам утечек.</summary>
/// <param name="Enabled">Политика паролей проекта включена.</param>
/// <param name="Available">Сервис проверки не отключён настройкой Keycloak (адрес off — закрытая сеть): иначе пароли не проверяются, что ни включай.</param>
public sealed record ProjectPwnedPasswordsSettings(bool Enabled, bool Available);

public static class ProjectPwnedPasswordsErrors
{
    /// <summary>Плагин ответил 401/403: у служебной учётки нет роли manage-sign-in.</summary>
    public static Error NotPermitted() =>
        Error.Failure("pwned_passwords.not_permitted", "Сервису входа не выдано право на настройки проверки паролей (роль manage-sign-in в Keycloak).");

    /// <summary>Плагин ответил 404 без тела: в Keycloak нет плагина проверки паролей (старый образ).</summary>
    public static Error NotInstalled() =>
        Error.Failure("pwned_passwords.not_installed", "Проверка паролей по базам утечек недоступна: в Keycloak нет плагина platform-pwned.");

    /// <summary>Плагин не принял настройку.</summary>
    public static Error Rejected(string message) =>
        Error.Validation("pwned_passwords.invalid", message);
}
