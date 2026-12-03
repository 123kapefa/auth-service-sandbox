namespace AuthService.Core.Features.NewDeviceNotices;

/// <summary>
/// Секция Notifications: уведомление человека о входе с нового устройства (17.2). Проверка значений — <see cref="NewDeviceNoticeOptionsValidator"/>.
/// </summary>
public sealed class NewDeviceNoticeOptions
{
    public const string SECTION_NAME = "Notifications";

    /// <summary>Самое большое значение NewDeviceMaxPerDay: больше суток подряд писать человеку нет смысла, а опечатка в лишний нуль заметна.</summary>
    public const int MAX_PER_DAY_LIMIT = 100;

    /// <summary>
    /// Сколько уведомлений о новых устройствах не больше за скользящие сутки человеку. По достижении лимита новые входы уведомлений не вызывают
    /// (метрика throttled). 0 — уведомления выключены в проекте целиком.
    /// </summary>
    public int NewDeviceMaxPerDay { get; init; } = 5;

    /// <summary>
    /// Через сколько часов после создания аккаунта человек без входов в окне хранения устройств считается «дремлющим»: его вход — с нового устройства (письмо), потому что
    /// окно очищается (Retention:LoginDeviceDays), и забытый аккаунт после очистки иначе молча принял бы вход злоумышленника как «первый». Аккаунт моложе — это регистрация или
    /// первый вход, письма нет. От 0 до <see cref="MAX_FIRST_LOGIN_GRACE_HOURS"/>.
    /// </summary>
    public int FirstLoginGraceHours { get; init; } = 1;

    /// <summary>Самое большое значение FirstLoginGraceHours — год.</summary>
    public const int MAX_FIRST_LOGIN_GRACE_HOURS = 24 * 365;

    /// <summary>
    /// Публичный адрес сервиса (origin, https://id.example.com): от него строится ссылка на «Устройства» в письме. Пусто — берётся адрес текущего запроса, но только если он есть
    /// в ReturnUrls:AllowedOrigins (подменённый заголовок Host не попадёт в письмо); иначе письмо уходит без ссылки. http допустим только для localhost.
    /// </summary>
    public string? PublicBaseUrl { get; init; }

    public bool Enabled => NewDeviceMaxPerDay > 0;
}
