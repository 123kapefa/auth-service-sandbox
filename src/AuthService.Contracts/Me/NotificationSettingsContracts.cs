namespace AuthService.Contracts.Me;

/// <summary>Настройки уведомлений человека (17.2).</summary>
/// <param name="NewDevice">Присылать уведомление о входе с нового устройства (по умолчанию да).</param>
/// <param name="NewDeviceAvailable">
/// Уведомления о новых устройствах работают в проекте (Notifications:NewDeviceMaxPerDay больше 0). false — проект их выключил целиком, настройка человека ни на что не влияет.
/// </param>
public sealed record NotificationSettingsResponse(bool NewDevice, bool NewDeviceAvailable);

/// <summary>Изменить настройки уведомлений.</summary>
/// <param name="NewDevice">true — присылать уведомления о входе с нового устройства; false — не присылать (выключить можно только после недавнего входа).</param>
public sealed record SetNotificationSettingsRequest(bool? NewDevice);
