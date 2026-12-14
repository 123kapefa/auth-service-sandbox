import { AuthServiceError, ErrorCodes, errorFromResponse, invalidResponseError, networkError } from "./errors.js";
import type { AccessChanges, AppMode, Envelope, LoginOptions, Me, RefreshResult, StepUpRequired } from "./types.js";

export interface AuthClientOptions {
  /** Адрес сервиса входа проекта, например `https://auth.shop.example.com`. */
  baseUrl: string;
  /** Реализация fetch (по умолчанию глобальная). Нужна в тестах и там, где fetch свой. */
  fetch?: typeof fetch;
  /**
   * Что слать с запросом. По умолчанию `include`: токены лежат в httpOnly-cookie сервиса, их браузер прикладывает сам.
   * Для запросов с сервера (cookie передаются вручную в `headers`) поставьте `omit`.
   */
  credentials?: RequestCredentials;
  /** Заголовки на каждый запрос (например, `Cookie` при вызове с сервера). */
  headers?: Record<string, string>;
  /** Сколько раз повторить запрос после 429 (по умолчанию 2). 0 — не повторять. */
  maxRetries?: number;
  /** Сколько секунд ждать между повторами, если Retry-After не прислан (по умолчанию 1). */
  defaultRetryDelaySeconds?: number;
  /** Дольше этого Retry-After не ждём: ошибка 429 отдаётся вызвавшему сразу (по умолчанию 30 с). */
  maxRetryDelaySeconds?: number;
  /** Пауза; подменяется в тестах. */
  sleep?: (ms: number) => Promise<void>;
  /** Сессия закончилась: refresh не принят (401). Здесь — уход на вход. */
  onSessionExpired?: (error: AuthServiceError) => void;
  /** После 401 access_changed токен обновлён: что стало доступно и что пропало. */
  onAccessChanged?: (changes: AccessChanges) => void;
  /**
   * Сервис ответил 401 `auth.step_up_required`: для этого действия нужно подтвердить вход. Токен не обновляется (это не
   * истёкший токен), запрос не повторяется, вызывающему приходит та же ошибка. Здесь — уход на повторный вход:
   * `location.assign(auth.loginUrl({ returnTo: location.href, reauth: true, level }))`; в React — `useStepUp()`.
   */
  onStepUpRequired?: (required: StepUpRequired, error: AuthServiceError) => void;
}

export interface RequestOptions {
  method?: string;
  /** Тело запроса; объект уходит как JSON. */
  body?: unknown;
  query?: Record<string, string | number | boolean | undefined | null>;
  headers?: Record<string, string>;
  signal?: AbortSignal;
  /** Не считать провал обновления «сессия закончилась»: проверка «есть ли вход» для анонима — штатный случай, а не повод уводить на вход. */
  quiet?: boolean;
}

/** Заголовок защиты от CSRF: меняющий запрос с cookie токена без него сервис отклоняет (403 auth.csrf_header_required). */
export const CSRF_HEADER = "X-Requested-With";
export const CSRF_HEADER_VALUE = "XMLHttpRequest";

const REFRESH_PATH = "/auth/refresh";
const defaultSleep = (ms: number) => new Promise<void>((resolve) => setTimeout(resolve, ms));

export interface AuthClient {
  /** Адрес страницы входа: `GET /auth/login` уводит на сервер входа. Переход делает вызывающий (`location.assign`). */
  loginUrl(options?: LoginOptions): string;
  /** Текущий человек и его права; 401 (после неудачного обновления) — ошибка AuthServiceError. */
  me(signal?: AbortSignal): Promise<Me>;
  /** Обновить токены (`POST /auth/refresh`); параллельные вызовы делят один запрос. */
  refresh(): Promise<RefreshResult>;
  /**
   * Подписаться на 401 `auth.step_up_required` (в дополнение к `onStepUpRequired`): так React-обвязка узнаёт, что нужно
   * подтверждение. Возвращает функцию отписки.
   */
  subscribeStepUp(listener: (required: StepUpRequired, error: AuthServiceError) => void): () => void;
  /**
   * Выйти: сессия завершается, cookie удаляются (`POST /auth/logout`). Если человек вошёл через вход сотрудников (ADR 0039), сервер отдаёт адрес выхода: в браузере клиент
   * переходит на него сам (иначе вход сотрудников остался бы открытым), вне браузера адрес возвращается результатом.
   */
  logout(): Promise<{ redirectTo: string | null }>;
  /** Режимы человека во всех приложениях проекта. */
  modes(): Promise<AppMode[]>;
  /** Переключить активный режим. */
  switchMode(activeMode: string, app?: string): Promise<void>;
  /**
   * Запрос к API сервиса с общей обработкой: CSRF-заголовок, повтор при 429, одно обновление токена и повтор при 401,
   * разбор ошибки. Возвращает `result` из ответа.
   */
  request<T>(path: string, options?: RequestOptions): Promise<T>;
}

export function createAuthClient(options: AuthClientOptions): AuthClient {
  const baseUrl = options.baseUrl.replace(/\/+$/, "");
  const credentials = options.credentials ?? "include";
  const maxRetries = options.maxRetries ?? 2;
  const defaultDelay = options.defaultRetryDelaySeconds ?? 1;
  const maxDelay = options.maxRetryDelaySeconds ?? 30;
  const sleep = options.sleep ?? defaultSleep;
  let refreshing: Promise<RefreshResult> | null = null;
  const stepUpListeners = new Set<(required: StepUpRequired, error: AuthServiceError) => void>();

  const doFetch = (input: string, init: RequestInit) => (options.fetch ?? globalThis.fetch)(input, init);

  function buildUrl(path: string, query?: RequestOptions["query"]): string {
    const url = new URL(baseUrl + (path.startsWith("/") ? path : `/${path}`));
    for (const [key, value] of Object.entries(query ?? {})) {
      if (value !== undefined && value !== null) {
        url.searchParams.set(key, String(value));
      }
    }

    return url.toString();
  }

  // Один сетевой запрос с повтором при 429. Успех — разобранный Envelope, ошибка — AuthServiceError.
  async function send<T>(path: string, request: RequestOptions): Promise<T | null> {
    const hasBody = request.body !== undefined;
    const headers: Record<string, string> = {
      Accept: "application/json",
      [CSRF_HEADER]: CSRF_HEADER_VALUE,
      ...options.headers,
      ...request.headers,
    };
    if (hasBody) {
      headers["Content-Type"] = "application/json";
    }

    const init: RequestInit = {
      method: request.method ?? "GET",
      headers,
      credentials,
      body: hasBody ? JSON.stringify(request.body) : undefined,
      signal: request.signal,
    };
    const url = buildUrl(path, request.query);

    for (let attempt = 0; ; attempt++) {
      let response: Response;
      try {
        response = await doFetch(url, init);
      } catch (cause) {
        if (cause instanceof DOMException && cause.name === "AbortError") {
          throw cause;
        }

        throw networkError(cause);
      }

      const body = await readBody(response);
      if (response.ok && !isErrorEnvelope(body)) {
        if (response.status === 204 || body === undefined) {
          return null;
        }

        if (typeof body === "object" && body !== null && "result" in body) {
          return (body as Envelope<T>).result;
        }

        throw invalidResponseError(response.status);
      }

      const error = errorFromResponse(response, body);
      if (response.status === 429 && attempt < maxRetries) {
        const delay = error.retryAfterSeconds ?? defaultDelay;
        if (delay <= maxDelay) {
          await sleep(delay * 1000);
          continue;
        }
      }

      throw error;
    }
  }

  async function readBody(response: Response): Promise<unknown> {
    const text = await response.text().catch(() => "");
    if (!text) {
      return undefined;
    }

    try {
      return JSON.parse(text) as unknown;
    } catch {
      return undefined; // не JSON (страница прокси) — ошибку построим по статусу
    }
  }

  function isErrorEnvelope(body: unknown): boolean {
    return typeof body === "object" && body !== null && (body as { isError?: unknown }).isError === true;
  }

  function refresh(): Promise<RefreshResult> {
    refreshing ??= (async () => {
      const result = await send<{ accessTokenExpiresAt: string; changes?: AccessChanges | null }>(REFRESH_PATH, {
        method: "POST",
      });
      if (!result) {
        throw invalidResponseError(200);
      }

      return { accessTokenExpiresAt: result.accessTokenExpiresAt, changes: result.changes ?? null };
    })().finally(() => {
      refreshing = null;
    });
    return refreshing;
  }

  async function request<T>(path: string, requestOptions: RequestOptions = {}): Promise<T> {
    try {
      return (await send<T>(path, requestOptions)) as T;
    } catch (error) {
      // 401: токен истёк или доступ изменился — одно обновление и повтор. Сам refresh не обновляем.
      if (!(error instanceof AuthServiceError) || error.status !== 401 || path === REFRESH_PATH) {
        throw error;
      }

      // Нужно подтвердить вход (step-up): токен в порядке, обновление не поможет — сообщаем и отдаём ошибку как есть.
      if (error.code === ErrorCodes.stepUpRequired) {
        const required = error.stepUp;
        if (required) {
          options.onStepUpRequired?.(required, error);
          for (const listener of stepUpListeners) {
            listener(required, error);
          }
        }

        throw error;
      }

      let refreshed: RefreshResult;
      try {
        refreshed = await refresh();
      } catch (refreshError) {
        if (!requestOptions.quiet && refreshError instanceof AuthServiceError && refreshError.status === 401) {
          options.onSessionExpired?.(refreshError);
        }

        throw refreshError;
      }

      if (error.accessChanged && refreshed.changes) {
        options.onAccessChanged?.(refreshed.changes);
      }

      return (await send<T>(path, requestOptions)) as T;
    }
  }

  return {
    loginUrl(loginOptions = {}) {
      const url = new URL(`${baseUrl}/auth/login`);
      if (loginOptions.returnTo) {
        url.searchParams.set("return_to", loginOptions.returnTo);
      }

      if (loginOptions.reauth) {
        url.searchParams.set("reauth", "true");
      }

      if (loginOptions.app) {
        url.searchParams.set("app", loginOptions.app);
      }

      if (loginOptions.level) {
        // Подтверждение действия: уровень имеет смысл только при повторном входе.
        url.searchParams.set("reauth", "true");
        url.searchParams.set("level", loginOptions.level);
      }

      return url.toString();
    },
    me: (signal) => request<Me>("/me/", { signal, quiet: true }),
    refresh,
    subscribeStepUp(listener) {
      stepUpListeners.add(listener);
      return () => {
        stepUpListeners.delete(listener);
      };
    },
    logout: async () => {
      let redirectTo: string | null = null;
      try {
        const result = await send<{ redirectTo?: string | null }>("/auth/logout", { method: "POST" });
        redirectTo = result?.redirectTo ?? null;
      } catch (error) {
        if (!(error instanceof AuthServiceError) || error.status !== 401) {
          throw error; // 401 — сессии и так нет: выход выполнен
        }
      }

      if (redirectTo && typeof window !== "undefined") {
        window.location.assign(redirectTo);
      }

      return { redirectTo };
    },
    modes: () => request<AppMode[]>("/auth/modes"),
    switchMode: async (activeMode, app) => {
      await request<unknown>("/auth/mode", { method: "POST", body: { activeMode, app } });
    },
    request,
  };
}
