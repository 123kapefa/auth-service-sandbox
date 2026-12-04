/** Настройки уведомлений человека (GET /me/notifications). */
export interface NotificationSettings {
  /** Присылать уведомление о входе с нового устройства (по умолчанию да). */
  newDevice: boolean;
  /** false — проект выключил такие уведомления целиком (Notifications:NewDeviceMaxPerDay = 0): настройка ни на что не влияет. */
  newDeviceAvailable: boolean;
}
