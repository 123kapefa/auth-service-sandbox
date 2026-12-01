namespace AuthService.Core.Features.Events;

/// <summary>Секция Events: как доставлять вебхуки и откуда брать события Keycloak (14.2).</summary>
public sealed class EventsOptions
{
    public const string SECTION_NAME = "Events";

    /// <summary>Разрешить http-адреса вебхуков. В бою нельзя (подпись защищает от подделки, но не от чтения): включают только на стенде и в разработке.</summary>
    public bool AllowHttp { get; init; }

    /// <summary>
    /// Разрешить адреса во внутренних сетях (localhost, 10.x, 192.168.x, 172.16–31.x, link-local и т. п.). По умолчанию нельзя: иначе администратор подписки
    /// заставил бы сервис ходить в то, до чего ему самому не добраться (метаданные облака, Keycloak, база). Включают, когда получатели живут во внутренней сети.
    /// </summary>
    public bool AllowPrivateAddresses { get; init; }

    /// <summary>Сколько секунд ждать ответ получателя (соединение и ответ вместе).</summary>
    public int TimeoutSeconds { get; init; } = 10;

    /// <summary>Сколько байт ответа читать: тело нам не нужно, длиннее — признак того, что отвечает не получатель событий.</summary>
    public int MaxResponseBytes { get; init; } = 65536;

    /// <summary>Как часто, секунды, опрашивать события Keycloak (создан, удалён, сменил почту). 0 — не опрашивать.</summary>
    public int KeycloakPollSeconds { get; init; } = 15;

    /// <summary>
    /// С запасом на сколько минут назад перечитывать события Keycloak: время события и наш опрос не совпадают, а отпечатки не дают взять событие дважды.
    /// </summary>
    public int KeycloakOverlapMinutes { get; init; } = 10;

    /// <summary>Сколько страниц (по 100) читать за один опрос: потолок на случай, когда Keycloak отдаёт слишком много событий сразу.</summary>
    public int KeycloakMaxPages { get; init; } = 20;

    /// <summary>Сколько дней помнить, что событие Keycloak уже взято.</summary>
    public int ProcessedRetentionDays { get; init; } = 30;
}
