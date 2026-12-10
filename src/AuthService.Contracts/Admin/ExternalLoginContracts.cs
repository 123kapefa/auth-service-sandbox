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
/// <param name="SignerUrl">Госуслуги: адрес сервиса подписи; у Яндекса null.</param>
/// <param name="CertificateHash">Госуслуги: хэш сертификата системы (ГОСТ Р 34.11-2012); у Яндекса null.</param>
/// <param name="Environment">Госуслуги: среда ЕСИА — test или prod; у Яндекса null.</param>
/// <param name="SignerTokenSet">Госуслуги: токен сервиса подписи задан (сам токен не возвращается никогда).</param>
/// <param name="CheckedAt">Госуслуги: когда пройдена проверка подключения по ТЕКУЩИМ значениям; null — не пройдена или значения менялись после неё.</param>
public sealed record ExternalLoginProviderResponse(
    string Alias,
    bool Configured,
    bool Enabled,
    string? ClientId,
    bool SecretSet,
    string? SecretHint,
    DateTimeOffset? SecretUpdatedAt,
    string CallbackUrl,
    string? SignerUrl = null,
    string? CertificateHash = null,
    string? Environment = null,
    bool SignerTokenSet = false,
    DateTimeOffset? CheckedAt = null);

/// <summary>PUT /auth/admin/external-login/{alias} — создать или изменить провайдера. Пустое поле — «не менять»; при первом сохранении нужны Client ID и секрет.</summary>
/// <param name="ClientId">Client ID: до 100 знаков, латиница, цифры, точка, дефис, подчёркивание.</param>
/// <param name="ClientSecret">Секрет: от 16 до 200 знаков без пробелов. Только на запись: после сохранения не показывается.</param>
/// <param name="Enabled">Включить или выключить вход; не задано — не менять (новый провайдер включается). Включить без секрета и Client ID нельзя.</param>
public sealed record SaveExternalLoginRequest(string? ClientId, string? ClientSecret, bool? Enabled);

/// <summary>
/// PUT /auth/admin/external-login/esia — создать или изменить Госуслуги (ЕСИА). Пустое поле — «не менять»; при создании нужны мнемоника, адрес сервиса подписи, хэш сертификата и среда.
/// Провайдер создаётся выключенным: включить можно только после проверки подключения (или с явным обходом).
/// </summary>
/// <param name="ClientId">Мнемоника системы в ЕСИА: до 100 знаков, латиница, цифры, точка, дефис, подчёркивание.</param>
/// <param name="SignerUrl">Адрес сервиса подписи: https (http — только во внутренней сети или для хостов, разрешённых оператором).</param>
/// <param name="SignerToken">Токен для вызова сервиса подписи (Authorization: Bearer), 16–500 знаков без пробелов. Только на запись: не возвращается.</param>
/// <param name="RemoveSignerToken">Удалить прежний токен (нужно при смене адреса на другой хост, если нового токена нет).</param>
/// <param name="CertificateHash">Хэш сертификата системы по ГОСТ Р 34.11-2012: 64 или 128 шестнадцатеричных знаков.</param>
/// <param name="Environment">Среда ЕСИА: test (тестовая) или prod (промышленная); задаёт адреса ЕСИА.</param>
/// <param name="Enabled">Включить или выключить вход; не задано — не менять.</param>
/// <param name="SkipCheck">Включить без пройденной проверки подключения (попадает в журнал).</param>
public sealed record SaveEsiaRequest(
    string? ClientId,
    string? SignerUrl,
    string? SignerToken,
    bool? RemoveSignerToken,
    string? CertificateHash,
    string? Environment,
    bool? Enabled,
    bool? SkipCheck);

/// <summary>Результат POST /auth/admin/external-login/esia/check — проверка подключения по сохранённым значениям.</summary>
/// <param name="Ok">Ни один шаг не провалился.</param>
/// <param name="Steps">Шаги: signer (сервис подписи отвечает), signature (подпись корректна), certificate (сертификат действует, хэш совпал).</param>
/// <param name="CheckedAt">Когда проверка пройдена; null — не пройдена.</param>
public sealed record EsiaCheckResponse(bool Ok, IReadOnlyList<EsiaCheckStepResponse> Steps, DateTimeOffset? CheckedAt);

/// <summary>Шаг проверки: Status — ok или failed; Message — короткий фиксированный текст (без тела ответа сервиса подписи и без токена).</summary>
public sealed record EsiaCheckStepResponse(string Id, string Status, string Message);
