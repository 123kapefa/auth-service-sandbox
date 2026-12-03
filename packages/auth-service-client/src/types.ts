/**
 * Типы публичного API сервиса входа. Написаны вручную по контрактам (src/AuthService.Contracts) и docs/api-errors.md.
 * Когда будет сгенерирована схема OpenAPI (14.5), этот файл заменяется сгенерированными типами: остальной код
 * зависит только от имён, экспортируемых отсюда.
 */

/** Вид ошибки (`error.type`), см. docs/api-errors.md. */
export type ApiErrorType =
  | "VALIDATION"
  | "NOT_FOUND"
  | "CONFLICT"
  | "AUTHENTICATION"
  | "AUTHORIZATION"
  | "RATE_LIMIT"
  | "FAILURE";

/** `Transient` — повтор позже может помочь (429, 503); `Permanent` — повторять без изменений бессмысленно. */
export type ApiErrorBehavior = "Transient" | "Permanent";

export interface ApiErrorMessage {
  /** Код — по нему программа решает, что делать. */
  code: string;
  /** Сообщение для человека; может меняться. */
  message: string;
  /** Поле запроса, если ошибка про него. */
  invalidField: string | null;
}

export interface ApiErrorBody {
  messages: ApiErrorMessage[];
  type: ApiErrorType;
  behavior: ApiErrorBehavior;
  /** Данные для клиента у некоторых ошибок: у `auth.step_up_required` — `level` и `maxAgeSeconds`. */
  details?: Record<string, unknown> | null;
}

/** Подтверждение действия (step-up): `recent` — повторный вход не старше срока, `second-factor` — то же и второй фактор. */
export type StepUpLevel = "recent" | "second-factor";

/** Что требует сервис, ответив 401 `auth.step_up_required` (тело: `error.details`). */
export interface StepUpRequired {
  level: StepUpLevel;
  /** Вход (и фактор) должны быть не старше стольких секунд. */
  maxAgeSeconds: number;
}

/** Единый ответ сервиса: либо `result`, либо `error`. */
export interface Envelope<T> {
  result: T | null;
  error: ApiErrorBody | null;
  isError: boolean;
  timeGenerated?: string;
  traceId?: string | null;
}

/** Что изменилось в доступе после умного обновления (AccessChangesResponse). */
export interface AccessChanges {
  addedPermissions: string[];
  removedPermissions: string[];
  addedRoles: string[];
  removedRoles: string[];
  activeMode: string | null;
}

/** Ответ POST /auth/refresh (RefreshResponse). Сами токены — в httpOnly-cookie, в тело не попадают. */
export interface RefreshResult {
  /** ISO-время истечения нового access-токена. */
  accessTokenExpiresAt: string;
  /** null — ничего не изменилось (или прошлого токена не было). */
  changes: AccessChanges | null;
}

/** Ответ GET /me/ (MeResponse): кто я, режим и права в нём. */
export interface Me {
  id: string | null;
  phone: string | null;
  activeMode: string | null;
  roles: string[];
  availableModes: string[];
  permissions: string[];
}

/** Элемент GET /auth/modes (AppModeResponse). */
export interface AppMode {
  app: string;
  name: string | null;
  modes: string[];
  activeMode: string | null;
}

/** Параметры страницы входа: GET /auth/login. */
export interface LoginOptions {
  /** Куда вернуться после входа (разрешённые адреса задаёт проект). */
  returnTo?: string;
  /** Войти заново даже при живой сессии. */
  reauth?: boolean;
  /** Код приложения (clientId): страницы входа в его оформлении. */
  app?: string;
  /**
   * Подтверждение действия (step-up), вместе с `reauth`: `second-factor` — сервис входа заново спросит и второй фактор
   * (если он не настроен, человек увидит, что его нужно настроить в кабинете, а не бесконечный цикл).
   */
  level?: StepUpLevel;
}
