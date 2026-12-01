/**
 * Адаптер NextAuth (v4 и Auth.js v5) для приложений проекта. Сервис входа стоит поверх Keycloak, поэтому приложение
 * на Next.js входит стандартным OIDC (код + PKCE) с realm проекта: страницу входа показывает сервер входа в оформлении
 * приложения, а адаптер даёт провайдер и колбэки `jwt`/`session` с обновлением access-токена по refresh-токену.
 * Пакет `next-auth` не импортируется: типы описаны по форме, поэтому адаптер работает с любой версией.
 *
 * ```ts
 * import NextAuth from "next-auth";
 * import { authServiceProvider, authServiceCallbacks } from "@platform/auth-service-client/next-auth";
 *
 * const options = {
 *   authority: "https://id.shop.example.com/realms/shop",
 *   clientId: "orders-web",
 * };
 * export const { handlers, auth } = NextAuth({
 *   providers: [authServiceProvider(options)],
 *   callbacks: authServiceCallbacks(options),
 * });
 * ```
 */

export interface AuthServiceNextAuthOptions {
  /** Адрес realm проекта: `https://id.shop.example.com/realms/shop`. */
  authority: string;
  /** Клиент приложения (`clientId` из add-app.py --web). */
  clientId: string;
  /** Секрет клиента; у публичного клиента (страница без сервера) не нужен. */
  clientSecret?: string;
  /** Код приложения для оформления страниц входа (параметр `app`). */
  app?: string;
  /** Запрашиваемые области (по умолчанию `openid`). */
  scope?: string;
  /** За сколько секунд до истечения обновлять токен (по умолчанию 30). */
  refreshSkewSeconds?: number;
  fetch?: typeof fetch;
  /** Текущее время в секундах; подменяется в тестах. */
  now?: () => number;
}

/** Форма провайдера OIDC, которую понимают NextAuth v4 и Auth.js v5. */
export interface AuthServiceProviderConfig {
  id: string;
  name: string;
  type: "oidc";
  issuer: string;
  clientId: string;
  clientSecret?: string;
  checks: ("pkce" | "state")[];
  client: { token_endpoint_auth_method: "client_secret_post" | "none" };
  authorization: { params: Record<string, string> };
}

export function authServiceProvider(options: AuthServiceNextAuthOptions): AuthServiceProviderConfig {
  const params: Record<string, string> = { scope: options.scope ?? "openid" };
  if (options.app) {
    params.app = options.app;
  }

  return {
    id: "auth-service",
    name: "Вход",
    type: "oidc",
    issuer: options.authority.replace(/\/+$/, ""),
    clientId: options.clientId,
    clientSecret: options.clientSecret,
    checks: ["pkce", "state"],
    client: { token_endpoint_auth_method: options.clientSecret ? "client_secret_post" : "none" },
    authorization: { params },
  };
}

/** Что адаптер хранит в JWT NextAuth. */
export interface AuthServiceJwt {
  accessToken?: string;
  refreshToken?: string;
  /** Когда истекает access-токен, секунды Unix. */
  expiresAt?: number;
  /** `RefreshTokenError` — обновить не удалось: нужен новый вход. */
  error?: "RefreshTokenError";
  [key: string]: unknown;
}

export interface AuthServiceAccount {
  access_token?: string;
  refresh_token?: string;
  expires_at?: number;
  expires_in?: number;
}

export interface AuthServiceSession {
  accessToken?: string;
  error?: "RefreshTokenError";
  [key: string]: unknown;
}

interface TokenResponse {
  access_token?: string;
  refresh_token?: string;
  expires_in?: number;
  error?: string;
}

/** Обновить токены по refresh-токену (ротация: новый refresh-токен заменяет прежний). */
export function refreshAccessToken(token: AuthServiceJwt, options: AuthServiceNextAuthOptions): Promise<AuthServiceJwt> {
  // Параллельные запросы страницы приходят с одним и тем же refresh-токеном: обновляем один раз, иначе ротация Keycloak отклонит остальные.
  const key = token.refreshToken;
  if (!key) {
    return refreshOnce(token, options);
  }

  const running = inFlight.get(key);
  if (running) {
    return running;
  }

  const started = refreshOnce(token, options).finally(() => {
    inFlight.delete(key);
  });
  inFlight.set(key, started);
  return started;
}

const inFlight = new Map<string, Promise<AuthServiceJwt>>();

async function refreshOnce(token: AuthServiceJwt, options: AuthServiceNextAuthOptions): Promise<AuthServiceJwt> {
  const now = options.now ?? (() => Math.floor(Date.now() / 1000));
  if (!token.refreshToken) {
    return { ...token, error: "RefreshTokenError" };
  }

  const body = new URLSearchParams({
    grant_type: "refresh_token",
    refresh_token: token.refreshToken,
    client_id: options.clientId,
  });
  if (options.clientSecret) {
    body.set("client_secret", options.clientSecret);
  }

  try {
    const response = await (options.fetch ?? fetch)(
      `${options.authority.replace(/\/+$/, "")}/protocol/openid-connect/token`,
      { method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" }, body },
    );
    if (response.status === 400 || response.status === 401) {
      return { ...token, error: "RefreshTokenError" }; // сессия закончилась или отозвана (invalid_grant)
    }

    if (!response.ok) {
      return token; // сбой Keycloak или лимит (5xx, 429): токен не трогаем, попробуем при следующем обращении
    }

    const tokens = (await response.json()) as TokenResponse;
    if (!tokens.access_token) {
      return token;
    }

    return {
      ...token,
      accessToken: tokens.access_token,
      refreshToken: tokens.refresh_token ?? token.refreshToken,
      expiresAt: now() + (tokens.expires_in ?? 300),
      error: undefined,
    };
  } catch {
    // Сбой сети: токен не меняем, следующая попытка — при следующем обращении к сессии.
    return token;
  }
}

/**
 * Колбэки `jwt` и `session`: при входе кладут токены в JWT, затем обновляют access-токен, пока он не истёк
 * (за `refreshSkewSeconds`). Если обновить нельзя, в сессии `error: "RefreshTokenError"` — приложение отправляет на вход.
 */
export function authServiceCallbacks(options: AuthServiceNextAuthOptions) {
  const now = options.now ?? (() => Math.floor(Date.now() / 1000));
  const skew = options.refreshSkewSeconds ?? 30;

  return {
    async jwt({ token, account }: { token: AuthServiceJwt; account?: AuthServiceAccount | null }): Promise<AuthServiceJwt> {
      if (account) {
        return {
          ...token,
          accessToken: account.access_token,
          refreshToken: account.refresh_token,
          expiresAt: account.expires_at ?? now() + (account.expires_in ?? 300),
          error: undefined,
        };
      }

      if (token.error || !token.expiresAt || now() < token.expiresAt - skew) {
        return token;
      }

      return refreshAccessToken(token, options);
    },
    async session<S extends AuthServiceSession>({ session, token }: { session: S; token: AuthServiceJwt }): Promise<S> {
      session.accessToken = token.accessToken;
      session.error = token.error;
      return session;
    },
  };
}
