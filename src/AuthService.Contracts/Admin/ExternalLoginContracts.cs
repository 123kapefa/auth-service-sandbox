namespace AuthService.Contracts.Admin;

/// <summary>Вход через внешнего провайдера (Яндекс ID) — GET /auth/admin/external-login. Секрета в ответе нет и быть не может.</summary>
/// <param name="Alias">Провайдер: yandex.</param>
/// <param name="Configured">Провайдер создан (Client ID и секрет заданы).</param>
/// <param name="Enabled">Вход через провайдера включён: на экране входа есть кнопка.</param>
/// <param name="ClientId">Client ID приложения у провайдера; null — не задан.</param>
/// <param name="SecretSet">Секрет задан.</param>
/// <param name="SecretHint">Последние 4 знака секрета — сверить с кабинетом провайдера; null — секрет не задан или его сменили вне админки.</param>
/// <param name="SecretUpdatedAt">Когда секрет сменили через админку; null — не известно.</param>
/// <param name="CallbackUrl">Адрес возврата, который нужно указать в кабинете провайдера.</param>
public sealed record ExternalLoginProviderResponse(
    string Alias,
    bool Configured,
    bool Enabled,
    string? ClientId,
    bool SecretSet,
    string? SecretHint,
    DateTimeOffset? SecretUpdatedAt,
    string CallbackUrl);

/// <summary>PUT /auth/admin/external-login/{alias} — создать или изменить провайдера. Пустое поле — «не менять»; при первом сохранении нужны Client ID и секрет.</summary>
/// <param name="ClientId">Client ID: до 100 знаков, латиница, цифры, точка, дефис, подчёркивание.</param>
/// <param name="ClientSecret">Секрет: от 16 до 200 знаков без пробелов. Только на запись: после сохранения не показывается.</param>
/// <param name="Enabled">Включить или выключить вход; не задано — не менять (новый провайдер включается). Включить без секрета и Client ID нельзя.</param>
public sealed record SaveExternalLoginRequest(string? ClientId, string? ClientSecret, bool? Enabled);
