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
}

/** Что сохранить; не заданное — не менять. Секрет уходит только на сервер и нигде не хранится. */
export interface ExternalLoginSave {
  clientId?: string;
  clientSecret?: string;
  enabled?: boolean;
}
