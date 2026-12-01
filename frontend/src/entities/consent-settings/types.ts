/** Согласие на обработку персональных данных проекта (GET /auth/admin/consent-settings). */
export interface ConsentSettings {
  enabled: boolean;
  /** Версия документа: смена заставляет всех согласиться заново. */
  version: string;
  /** Ссылка https на документ. */
  url: string;
  /** Текст согласия; null — стандартный. */
  text: string | null;
}

/** Что отправляем (PUT /auth/admin/consent-settings) — целиком. */
export type ConsentSettingsChanges = ConsentSettings;

/** Пределы — как у сервиса (ConsentRules). */
export const CONSENT_LIMITS = { version: 64, url: 2000, text: 2000 } as const;
