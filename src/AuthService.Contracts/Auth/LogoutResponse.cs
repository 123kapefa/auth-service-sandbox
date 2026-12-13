namespace AuthService.Contracts.Auth;

/// <summary>
/// Ответ на POST /auth/logout. <c>RedirectTo</c> — только при входе в админку через вход сотрудников (19.4): браузер надо увести на этот адрес, тогда Keycloak завершит
/// сессию проекта и вход сотрудников и вернёт на главную. Нет адреса — сессия уже завершена, переходить некуда.
/// </summary>
/// <param name="RedirectTo">Адрес выхода на сервере входа или null.</param>
public sealed record LogoutResponse(string? RedirectTo);
