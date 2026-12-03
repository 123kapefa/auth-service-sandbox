"use client";

import { createContext, useContext, useEffect, useRef, useState, type ReactNode } from "react";
import type { AuthClient } from "./client.js";
import { AuthServiceError } from "./errors.js";
import type { LoginOptions, Me, StepUpRequired } from "./types.js";

export type AuthStatus = "loading" | "authenticated" | "unauthenticated" | "error";

export interface AuthContextValue {
  status: AuthStatus;
  /** Текущий человек; null, пока не вошёл или идёт загрузка. */
  user: Me | null;
  /** Ошибка последней загрузки (сеть, сбой сервиса); при `unauthenticated` — null. */
  error: AuthServiceError | null;
  /** Есть ли право в активном режиме. */
  can(permission: string): boolean;
  /** Перейти на страницу входа. */
  login(options?: LoginOptions): void;
  /** Выйти и сбросить состояние. */
  logout(): Promise<void>;
  /** Перечитать «кто я» (после смены режима, обновления доступа). */
  reload(): Promise<void>;
  /** Сервис потребовал подтвердить вход для действия (401 `auth.step_up_required`); null — не требовал или уже подтвердили/отклонили. */
  stepUp: StepUpRequired | null;
  /** Отправить человека подтвердить вход (`/auth/login?reauth=true&level=…`); вернётся на `returnTo` (по умолчанию — эта страница). */
  confirmStepUp(options?: Pick<LoginOptions, "returnTo" | "app">): void;
  /** Человек отказался подтверждать: убрать запрос. */
  dismissStepUp(): void;
  client: AuthClient;
}

const AuthContext = createContext<AuthContextValue | null>(null);

export interface AuthProviderProps {
  client: AuthClient;
  /** Как уйти на вход; по умолчанию `window.location.assign`. */
  navigate?: (url: string) => void;
  /** Параметры входа по умолчанию (например, `app`). */
  loginOptions?: LoginOptions;
  children: ReactNode;
}

function defaultNavigate(url: string): void {
  window.location.assign(url);
}

/** Провайдер состояния входа: при монтировании спрашивает «кто я» (с обновлением токена при 401). */
export function AuthProvider({ client, navigate = defaultNavigate, loginOptions, children }: AuthProviderProps) {
  const [status, setStatus] = useState<AuthStatus>("loading");
  const [user, setUser] = useState<Me | null>(null);
  const [error, setError] = useState<AuthServiceError | null>(null);
  const [stepUp, setStepUp] = useState<StepUpRequired | null>(null);
  const generation = useRef(0);

  async function load(): Promise<void> {
    const current = ++generation.current; // ответ устаревшего запроса не затирает свежий
    try {
      const me = await client.me();
      if (current !== generation.current) {
        return;
      }

      setUser(me);
      setError(null);
      setStatus("authenticated");
    } catch (caught) {
      if (current !== generation.current) {
        return;
      }

      setUser(null);
      if (caught instanceof AuthServiceError && caught.status === 401) {
        setError(null);
        setStatus("unauthenticated");
      } else {
        setError(caught instanceof AuthServiceError ? caught : null);
        setStatus("error");
      }
    }
  }

  useEffect(() => {
    void load();
    return () => {
      generation.current++; // размонтирование: ответ больше не нужен
    };
    // load зависит только от client
  }, [client]);

  // 401 auth.step_up_required из любого запроса клиента: запрос подтверждения доступен через useStepUp().
  useEffect(() => client.subscribeStepUp((required) => setStepUp(required)), [client]);

  const value: AuthContextValue = {
    status,
    user,
    error,
    can: (permission) => user?.permissions.includes(permission) ?? false,
    login: (options) => navigate(client.loginUrl({ ...loginOptions, ...options })),
    logout: async () => {
      await client.logout();
      generation.current++;
      setUser(null);
      setError(null);
      setStatus("unauthenticated");
    },
    reload: load,
    stepUp,
    confirmStepUp: (options) => {
      if (!stepUp) {
        return;
      }

      navigate(
        client.loginUrl({
          ...loginOptions,
          returnTo: options?.returnTo ?? (typeof window === "undefined" ? undefined : window.location.href),
          ...(options?.app ? { app: options.app } : {}),
          reauth: true,
          level: stepUp.level,
        }),
      );
    },
    dismissStepUp: () => setStepUp(null),
    client,
  };

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

/** Состояние входа и действия. Работает только внутри `AuthProvider`. */
export function useAuth(): AuthContextValue {
  const value = useContext(AuthContext);
  if (!value) {
    throw new Error("useAuth нужно вызывать внутри <AuthProvider>");
  }

  return value;
}

/**
 * Подтверждение действия (step-up): когда запрос вернул 401 `auth.step_up_required`, `required` — что нужно (`level`,
 * `maxAgeSeconds`). Покажите человеку «Подтвердите вход» и вызовите `confirm()`: он уйдёт на повторный вход
 * (`/auth/login?reauth=true&level=…`) и вернётся на эту страницу; после возврата повторите действие. `dismiss()` убирает запрос.
 * Работает только внутри `AuthProvider`.
 */
export function useStepUp(): {
  required: StepUpRequired | null;
  confirm: AuthContextValue["confirmStepUp"];
  dismiss: () => void;
} {
  const { stepUp, confirmStepUp, dismissStepUp } = useAuth();
  return { required: stepUp, confirm: confirmStepUp, dismiss: dismissStepUp };
}
