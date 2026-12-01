namespace AuthService.Contracts.Admin;

/// <summary>
/// Согласие на обработку персональных данных — GET /auth/admin/consent-settings: настройки проекта.
/// Смена версии заставляет всех пользователей согласиться заново при следующем входе.
/// </summary>
/// <param name="Enabled">Спрашивать ли согласие при входе.</param>
/// <param name="Version">Версия документа (до 64 символов).</param>
/// <param name="Url">Ссылка https на документ.</param>
/// <param name="Text">Текст согласия (до 2000 символов); null — стандартный.</param>
public sealed record ConsentSettingsResponse(bool Enabled, string Version, string Url, string? Text);

/// <summary>PUT /auth/admin/consent-settings — настройки целиком. Включено — версия и ссылка обязательны.</summary>
public sealed record SetConsentSettingsRequest(bool? Enabled, string? Version, string? Url, string? Text);

/// <summary>Согласие пользователя в карточке: какую версию, когда и каким способом входа.</summary>
/// <param name="Version">Версия документа, на которую согласился.</param>
/// <param name="At">Когда.</param>
/// <param name="Channel">Способ входа, при котором согласился (как записал плагин).</param>
/// <param name="Outdated">Не актуально: версия отличается от текущей версии проекта (при включённом согласии).</param>
public sealed record UserConsentResponse(string Version, DateTimeOffset? At, string? Channel, bool Outdated);
