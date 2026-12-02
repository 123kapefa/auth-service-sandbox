namespace AuthService.Contracts.Admin;

/// <summary>
/// Проверка паролей по базам утечек — GET /auth/admin/pwned-password-settings: настройка проекта. При установке и смене пароля
/// наружу уходят только первые 5 символов хеша; пароль из утечек не принимается.
/// </summary>
/// <param name="Enabled">Проверять пароли по базам утечек.</param>
/// <param name="Available">Сервис проверки доступен для этого сервера входа; false — отключён в Keycloak (закрытая сеть), пароли не проверяются.</param>
public sealed record PwnedPasswordSettingsResponse(bool Enabled, bool Available);

/// <summary>PUT /auth/admin/pwned-password-settings — включить или выключить проверку.</summary>
public sealed record SetPwnedPasswordSettingsRequest(bool? Enabled);
