namespace AuthService.Contracts.Admin;

/// <summary>Подписка сервиса на события пользователя и доступа (ключ подписи не показывается — только при создании и перевыпуске).</summary>
/// <param name="Id">Номер подписки.</param>
/// <param name="Name">Название: «Уведомления: профили».</param>
/// <param name="Url">Куда приходят события (POST).</param>
/// <param name="EventTypes">Какие типы событий приходят; пусто — все.</param>
/// <param name="App">События только этого приложения (clientId); null — всех. События аккаунта целиком (заблокирован, удалён) приходят в любом случае.</param>
/// <param name="Enabled">Включена ли: выключенная ничего не получает, и события за время паузы ей не досылаются.</param>
/// <param name="SecretVersion">Версия ключа подписи (растёт при перевыпуске; приходит в заголовке X-Auth-Key-Version).</param>
/// <param name="CreatedAt">Когда создана.</param>
/// <param name="LastSuccessAt">Когда получатель последний раз принял событие.</param>
/// <param name="LastFailureAt">Когда доставка последний раз не удалась.</param>
/// <param name="LastError">Причина последнего сбоя (пусто, если после него доставка прошла).</param>
public sealed record SubscriptionResponse(
    Guid Id,
    string Name,
    string Url,
    IReadOnlyList<string> EventTypes,
    string? App,
    bool Enabled,
    int SecretVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastSuccessAt,
    DateTimeOffset? LastFailureAt,
    string? LastError);

/// <summary>Подписка создана или ключ перевыпущен: ключ показывается один раз — сохраните его в настройки получателя.</summary>
/// <param name="Subscription">Подписка.</param>
/// <param name="Secret">Ключ подписи (whsec_…): им получатель проверяет подпись каждого события.</param>
public sealed record IssuedSubscriptionResponse(SubscriptionResponse Subscription, string Secret);

/// <summary>POST /auth/admin/subscriptions — подписаться на события.</summary>
/// <param name="Name">Название для админки.</param>
/// <param name="Url">Адрес получателя: https (http — только если разрешено настройкой Events:AllowHttp).</param>
/// <param name="EventTypes">Какие типы событий слать; пусто — все.</param>
/// <param name="App">События только этого приложения (clientId); пусто — всех.</param>
public sealed record CreateSubscriptionRequest(string? Name, string? Url, IReadOnlyList<string>? EventTypes = null, string? App = null);

/// <summary>PUT /auth/admin/subscriptions/{id} — изменить подписку целиком (ключ не меняется).</summary>
/// <param name="Name">Название.</param>
/// <param name="Url">Адрес получателя.</param>
/// <param name="EventTypes">Какие типы событий слать; пусто — все.</param>
/// <param name="App">Только это приложение; пусто — все.</param>
/// <param name="Enabled">Включена ли.</param>
public sealed record UpdateSubscriptionRequest(string? Name, string? Url, IReadOnlyList<string>? EventTypes, string? App, bool? Enabled);

/// <summary>Тип события, на который можно подписаться.</summary>
/// <param name="Type">Тип: user.blocked.</param>
/// <param name="Description">Что произошло.</param>
public sealed record EventTypeResponse(string Type, string Description);
