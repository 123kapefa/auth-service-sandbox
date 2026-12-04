namespace AuthService.Contracts.Admin;

/// <summary>
/// Второй фактор для ролей с правами управления — GET /auth/admin/second-factor-settings: настройка проекта. Включено — люди с ролью,
/// дающей право управлять ролями (users.roles.manage, roles.manage), при следующем входе не войдут, пока не настроят приложение-
/// аутентификатор или ключ доступа. Покупатели и ключи сервисов не затронуты.
/// </summary>
/// <param name="Enabled">Требовать второй фактор у ролей с правами управления.</param>
public sealed record SecondFactorSettingsResponse(bool Enabled);

/// <summary>PUT /auth/admin/second-factor-settings — включить или выключить требование.</summary>
public sealed record SetSecondFactorSettingsRequest(bool? Enabled);
