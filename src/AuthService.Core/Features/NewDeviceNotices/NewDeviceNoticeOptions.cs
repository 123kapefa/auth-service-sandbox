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

    public bool Enabled => NewDeviceMaxPerDay > 0;
}
