import { type SignInMethods } from "@/entities/account-security";
import { type SupportOutcome } from "@/shared/lib/notify";

/** Строка списка пользователей (GET /auth/admin/users). */
export interface UserListItem {
  id: string;
  username: string;
  phone: string | null;
  email: string | null;
  /** Роли сотрудника через запятую или customer. */
  role: string;
  createdAt: string;
  isRestricted: boolean;
  restrictionReason: string | null;
  restrictedAt: string | null;
}

export interface UsersPage {
  items: UserListItem[];
  page: number;
  pageSize: number;
  hasMore: boolean;
}

/** Карточка (GET /auth/admin/users/{id}). */
export interface UserDetail extends UserListItem {
  availableRoles: string[];
  activeMode: string | null;
  hasPassword: boolean;
  lastLoginAt: string | null;
  hasTwoFactor: boolean;
  /** Второй фактор обязателен по роли: проект включил требование, у человека роль с правами управления. */
  secondFactorRequired?: boolean;
  /** Защищённый владелец проекта (ADR 0035): другие админы не меняют его доступ; метку ставит и снимает только скрипт на сервере. */
  ownerProtected?: boolean;
  /** Согласие на обработку данных; null — не давал. */
  consent: UserConsent | null;
  /** Человек запросил удаление аккаунта: когда он будет удалён; null — не запрашивал. */
  deletionScheduledAt: string | null;
  /** Ключи доступа человека: только подписи и даты (без Id, публичных ключей и секретов). */
  passkeys?: UserPasskey[] | null;
  /** Набор кодов восстановления; null — набора нет. */
  recoveryCodes?: UserRecoveryCodes | null;
}

/** Ответ действия «Сменить номер»: карточка после смены и итог побочных шагов (смена уже сделана в любом случае). */
export interface ChangePhoneResult extends SupportOutcome {
  user: UserDetail;
}

/** Ответ действия «Отвязать внешний вход»: способы входа после отвязки и итог побочных шагов. */
export interface UnlinkExternalLoginResult extends SupportOutcome {
  methods: SignInMethods;
}

/** Ключ доступа в карточке: подпись, которую дал человек, и когда добавлен. */
export interface UserPasskey {
  label: string | null;
  createdAt: string;
}

/** Набор кодов восстановления: когда создан и сколько неиспользованных осталось (самих кодов у сервиса нет). */
export interface UserRecoveryCodes {
  createdAt: string;
  remaining: number | null;
  total: number | null;
}

/** Согласие пользователя: версия, когда и каким способом входа. */
export interface UserConsent {
  version: string;
  at: string | null;
  channel: string | null;
  /** Версия не та, что сейчас у проекта (при включённом согласии). */
  outdated: boolean;
}

/** Доступ к приложению (GET /auth/admin/users/{id}/apps). */
export interface AppAccess {
  clientId: string;
  name: string | null;
  hasAccess: boolean;
}

/** Сессия (GET /auth/admin/users/{id}/sessions). */
export interface UserSession {
  id: string;
  ipAddress: string | null;
  /** «Chrome · macOS» — браузер, с которого вошли; null — не узнали. */
  deviceLabel: string | null;
  createdAt: string;
  lastSeenAt: string;
  apps: string[];
}
