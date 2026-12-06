using SharedKernel;

namespace AuthService.Core.Abstractions;

public static class IdentityProviderErrors
{
    /// <summary>Код или refresh-токен не принят: истёк, уже использован, сессия завершена или пользователь заблокирован.</summary>
    public static Error GrantRejected() =>
        Error.Authentication("auth.session.invalid", "Сессия недействительна. Войдите заново.");

    /// <summary>Сервер входа недоступен или ответил ошибкой — можно повторить позже.</summary>
    public static Error Unavailable() =>
        Error.Failure("auth.provider.unavailable", "Сервер входа временно недоступен.").AsTransient();

    /// <summary>logout_token не прошёл проверку (подпись, издатель, адресат, событие).</summary>
    public static Error LogoutTokenInvalid() =>
        Error.Validation("auth.logout_token.invalid", "logout_token недействителен.");

    /// <summary>Нет такого приложения (клиента с ролями) или служебной учётке не дано право на него.</summary>
    public static Error AppNotFound() =>
        Error.NotFound("apps.not_found", "Приложение не найдено.");

    /// <summary>Роль или право с таким именем уже есть.</summary>
    public static Error RoleExists(string name) =>
        Error.Conflict("roles.exists", $"Роль или право «{name}» уже есть.");

    /// <summary>Нет такой роли или права.</summary>
    public static Error RoleNotFound(string name) =>
        Error.NotFound("roles.not_found", $"Роль или право «{name}» не найдено.");

    /// <summary>Пользователя с таким id нет.</summary>
    public static Error UserNotFound() =>
        Error.NotFound("users.not_found", "Пользователь не найден.");

    /// <summary>
    /// Keycloak ответил 409 на запись логина: такой логин уже есть у другого аккаунта (гонка: номер заняли между проверкой и записью). Логин меняется только
    /// вместе со сменой номера, поэтому это — «номер занят».
    /// </summary>
    public static Error UsernameTaken() =>
        Error.Conflict("users.phone_taken", "Этот номер уже занят другим аккаунтом.");

    /// <summary>Человек с таким логином или почтой уже есть (409 при создании).</summary>
    public static Error UserExists() =>
        Error.Conflict("users.exists", "Человек с такой почтой или номером уже есть.");

    /// <summary>Пароль не прошёл политику проекта (400 при установке пароля).</summary>
    public static Error PasswordRejected() =>
        Error.Validation("users.password_rejected", "Пароль не подходит политике проекта.");
}
