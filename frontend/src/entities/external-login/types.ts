/** Провайдер внешнего входа (GET /auth/admin/external-login). Секрета здесь нет: только «задан», последние знаки и дата. */
export interface ExternalLoginProvider {
  alias: string;
  /** Провайдер создан (Client ID и секрет заданы). */
  configured: boolean;
  /** Вход включён: на экране входа есть кнопка. */
  enabled: boolean;
  clientId: string | null;
  secretSet: boolean;
  /** Последние 4 знака секрета; null — секрет не задан или его сменили вне админки. */
  secretHint: string | null;
  secretUpdatedAt: string | null;
  /** Адрес возврата, который нужно указать в кабинете провайдера. */
  callbackUrl: string;
  /** Госуслуги: адрес сервиса подписи; у Яндекса null. */
  signerUrl?: string | null;
  /** Госуслуги: хэш сертификата системы (ГОСТ Р 34.11-2012). */
  certificateHash?: string | null;
  /** Госуслуги: среда ЕСИА — test или prod. */
  environment?: string | null;
  /** Госуслуги: токен сервиса подписи задан (сам токен не возвращается никогда). */
  signerTokenSet?: boolean;
  /** Госуслуги: когда пройдена проверка подключения по ТЕКУЩИМ значениям; null — не пройдена или значения менялись после неё. */
  checkedAt?: string | null;
}

/** Что сохранить; не заданное — не менять. Секрет уходит только на сервер и нигде не хранится. */
export interface ExternalLoginSave {
  clientId?: string;
  clientSecret?: string;
  enabled?: boolean;
}

/** Госуслуги: что сохранить; не заданное — не менять. Токен сервиса подписи уходит только на сервер и нигде не хранится. */
export interface EsiaSave {
  clientId?: string;
  signerUrl?: string;
  signerToken?: string;
  removeSignerToken?: boolean;
  certificateHash?: string;
  environment?: string;
  enabled?: boolean;
  /** Включить без пройденной проверки подключения (попадает в журнал). */
  skipCheck?: boolean;
}

/** Шаг проверки подключения: signer — сервис подписи отвечает, signature — подпись корректна, certificate — сертификат действует и хэш совпал. */
export interface EsiaCheckStep {
  id: string;
  status: "ok" | "failed";
  message: string;
}

export interface EsiaCheck {
  ok: boolean;
  steps: EsiaCheckStep[];
  checkedAt: string | null;
}
