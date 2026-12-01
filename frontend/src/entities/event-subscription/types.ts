/** Подписка сервиса проекта на события пользователя и доступа (GET /auth/admin/subscriptions). Ключа подписи в списке нет. */
export interface EventSubscription {
  id: string;
  name: string;
  /** Куда приходят события (POST). */
  url: string;
  /** Какие типы событий приходят; пусто — все. */
  eventTypes: string[];
  /** События только этого приложения (clientId); null — всех. События аккаунта целиком приходят в любом случае. */
  app: string | null;
  enabled: boolean;
  /** Версия ключа подписи: растёт при перевыпуске, приходит получателю в заголовке X-Auth-Key-Version. */
  secretVersion: number;
  createdAt: string;
  lastSuccessAt: string | null;
  lastFailureAt: string | null;
  /** Причина последнего сбоя; null — после него доставка прошла (или сбоев не было). */
  lastError: string | null;
}

/** Ответ на создание и перевыпуск ключа: ключ подписи показывается один раз. */
export interface IssuedSubscription {
  subscription: EventSubscription;
  secret: string;
}

/** Тип события, на который можно подписаться (GET /auth/admin/subscriptions/event-types). */
export interface EventTypeInfo {
  type: string;
  description: string;
}

export interface SubscriptionDraft {
  name: string;
  url: string;
  eventTypes: string[];
  app: string | null;
}

export interface SubscriptionUpdate extends SubscriptionDraft {
  enabled: boolean;
}
