import type { ApiErrorBehavior, ApiErrorMessage, ApiErrorType, StepUpRequired } from "./types.js";

/** Коды, на которые клиент реагирует сам. */
export const ErrorCodes = {
  network: "network.error",
  invalidResponse: "response.invalid",
  tokenExpired: "auth.token_expired",
  accessChanged: "auth.access_changed",
  rateLimited: "auth.rate_limited",
  csrfHeaderRequired: "auth.csrf_header_required",
  /** Действие требует свежего подтверждения: обновлять токен бесполезно, нужен повторный вход (`stepUp`). */
  stepUpRequired: "auth.step_up_required",
} as const;

export interface AuthServiceErrorInit {
  status: number;
  messages: ApiErrorMessage[];
  type: ApiErrorType;
  behavior: ApiErrorBehavior;
  traceId?: string | null;
  /** Секунд до повтора из заголовка Retry-After (429, 503). */
  retryAfterSeconds?: number | null;
  /** Ответ пришёл с `WWW-Authenticate: …access_changed` — токен надо обновить и повторить запрос. */
  accessChanged?: boolean;
  /** Тело `error.details` (как есть). */
  details?: Record<string, unknown> | null;
  cause?: unknown;
}

/**
 * Ошибка сервиса входа в едином формате (docs/api-errors.md). Решайте по `code` и `behavior`, человеку показывайте
 * `message`, в обращения в поддержку вкладывайте `traceId`. Сбой сети и неразборчивый ответ приводятся к той же форме:
 * `status` 0 или реальный статус, `behavior` — `Transient` для сети.
 */
export class AuthServiceError extends Error {
  readonly status: number;
  readonly code: string;
  readonly type: ApiErrorType;
  readonly behavior: ApiErrorBehavior;
  readonly invalidField: string | null;
  readonly messages: ApiErrorMessage[];
  readonly traceId: string | null;
  readonly retryAfterSeconds: number | null;
  readonly accessChanged: boolean;
  /** Данные ошибки (`error.details`); у `auth.step_up_required` — см. `stepUp`. */
  readonly details: Record<string, unknown> | null;

  constructor(init: AuthServiceErrorInit) {
    const first = init.messages[0];
    super(first?.message ?? "Ошибка сервиса", init.cause === undefined ? undefined : { cause: init.cause });
    this.name = "AuthServiceError";
    this.status = init.status;
    this.code = first?.code ?? "unknown";
    this.type = init.type;
    this.behavior = init.behavior;
    this.invalidField = first?.invalidField ?? null;
    this.messages = init.messages;
    this.traceId = init.traceId ?? null;
    this.retryAfterSeconds = init.retryAfterSeconds ?? null;
    this.accessChanged = init.accessChanged ?? false;
    this.details = init.details ?? null;
  }

  /**
   * Что требует сервис, если это 401 `auth.step_up_required` (подтвердите вход: `level`, `maxAgeSeconds`); иначе null.
   * Повторный вход — `client.loginUrl({ returnTo, reauth: true, level })`.
   */
  get stepUp(): StepUpRequired | null {
    if (this.code !== ErrorCodes.stepUpRequired) {
      return null;
    }

    const level = this.details?.level;
    const maxAgeSeconds = this.details?.maxAgeSeconds;
    return level === "recent" || level === "second-factor"
      ? { level, maxAgeSeconds: typeof maxAgeSeconds === "number" ? maxAgeSeconds : 0 }
      : null;
  }

  /** Повтор того же запроса позже может помочь. */
  get isTransient(): boolean {
    return this.behavior === "Transient";
  }

  /** Сессии нет или она закончилась: нужен вход. */
  get isUnauthenticated(): boolean {
    return this.status === 401;
  }
}

export function isAuthServiceError(error: unknown): error is AuthServiceError {
  return error instanceof AuthServiceError;
}

/** Код ошибки сервиса или null (чужая ошибка). */
export function getErrorCode(error: unknown): string | null {
  return error instanceof AuthServiceError ? error.code : null;
}

const ERROR_TYPES: readonly ApiErrorType[] = [
  "VALIDATION",
  "NOT_FOUND",
  "CONFLICT",
  "AUTHENTICATION",
  "AUTHORIZATION",
  "RATE_LIMIT",
  "FAILURE",
];

function typeByStatus(status: number): ApiErrorType {
  switch (status) {
    case 401:
      return "AUTHENTICATION";
    case 403:
      return "AUTHORIZATION";
    case 404:
      return "NOT_FOUND";
    case 409:
      return "CONFLICT";
    case 429:
      return "RATE_LIMIT";
    case 400:
    case 405:
    case 413:
    case 415:
      return "VALIDATION";
    default:
      return "FAILURE";
  }
}

function isTransientStatus(status: number): boolean {
  return status === 429 || status === 503 || status === 408;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null;
}

function parseMessages(value: unknown): ApiErrorMessage[] {
  if (!Array.isArray(value)) {
    return [];
  }

  return value.filter(isRecord).map((item) => ({
    code: typeof item.code === "string" ? item.code : "unknown",
    message: typeof item.message === "string" ? item.message : "",
    invalidField: typeof item.invalidField === "string" ? item.invalidField : null,
  }));
}

/** Retry-After: секунды или HTTP-дата. Некорректное значение — null. */
export function parseRetryAfter(value: string | null | undefined, now: () => number = Date.now): number | null {
  if (!value) {
    return null;
  }

  const trimmed = value.trim();
  if (/^\d+$/.test(trimmed)) {
    return Number(trimmed);
  }

  const date = Date.parse(trimmed);
  if (Number.isNaN(date)) {
    return null;
  }

  return Math.max(0, Math.ceil((date - now()) / 1000));
}

/**
 * Превращает ответ с ошибкой в AuthServiceError. Разбирает единый формат; если тела нет или оно не в формате
 * (прокси, гейтвей), строит ошибку по статусу — клиенту всегда достаётся одна форма.
 */
export function errorFromResponse(response: Response, body: unknown, now: () => number = Date.now): AuthServiceError {
  const retryAfterSeconds = parseRetryAfter(response.headers.get("Retry-After"), now);
  const accessChanged = (response.headers.get("WWW-Authenticate") ?? "").includes("access_changed");
  const traceId =
    (isRecord(body) && typeof body.traceId === "string" ? body.traceId : null) ?? response.headers.get("X-Trace-Id");

  const error = isRecord(body) && isRecord(body.error) ? body.error : null;
  const messages = error ? parseMessages(error.messages) : [];
  if (error && messages.length > 0) {
    const type = ERROR_TYPES.find((candidate) => candidate === error.type) ?? typeByStatus(response.status);
    const behavior: ApiErrorBehavior =
      error.behavior === "Transient" || error.behavior === "Permanent"
        ? error.behavior
        : isTransientStatus(response.status)
          ? "Transient"
          : "Permanent";
    const details = isRecord(error.details) ? error.details : null;
    return new AuthServiceError({ status: response.status, messages, type, behavior, traceId, retryAfterSeconds, accessChanged, details });
  }

  return new AuthServiceError({
    status: response.status,
    messages: [{ code: "http.error", message: response.statusText || `Ошибка ${response.status}`, invalidField: null }],
    type: typeByStatus(response.status),
    behavior: isTransientStatus(response.status) ? "Transient" : "Permanent",
    traceId,
    retryAfterSeconds,
    accessChanged,
  });
}

/** Сбой сети (сервис недоступен, обрыв, CORS): повтор позже может помочь. */
export function networkError(cause: unknown): AuthServiceError {
  return new AuthServiceError({
    status: 0,
    messages: [{ code: ErrorCodes.network, message: "Сервис недоступен — проверьте соединение", invalidField: null }],
    type: "FAILURE",
    behavior: "Transient",
    cause,
  });
}

/** Успешный статус, но тело не в формате сервиса. */
export function invalidResponseError(status: number, cause?: unknown): AuthServiceError {
  return new AuthServiceError({
    status,
    messages: [{ code: ErrorCodes.invalidResponse, message: "Неожиданный ответ сервиса", invalidField: null }],
    type: "FAILURE",
    behavior: "Permanent",
    cause,
  });
}
