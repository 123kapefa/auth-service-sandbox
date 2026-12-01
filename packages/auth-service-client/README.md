# @platform/auth-service-client

TypeScript-клиент сервиса входа для сервисов проекта (не для админки). Без зависимостей; React нужен только для `./react`.

- вход, обновление и выход по публичному API сервиса (`/auth/login`, `/auth/refresh`, `/auth/logout`, `/me/`, `/auth/modes`, `/auth/mode`);
- единый формат ошибок ([docs/api-errors.md](../../docs/api-errors.md)) разбирается в `AuthServiceError` (`code`, `type`, `behavior`, `traceId`, `retryAfterSeconds`);
- 429: повтор с ожиданием `Retry-After` (по умолчанию 2 повтора, ждать не дольше 30 с);
- 401: одно обновление токена на все параллельные запросы и повтор; `access_changed` сообщается через `onAccessChanged`;
- CSRF: каждый запрос несёт `X-Requested-With: XMLHttpRequest`, cookie токенов уходят с `credentials: "include"`.

## Клиент

```ts
import { createAuthClient, AuthServiceError } from "@platform/auth-service-client";

const auth = createAuthClient({
  baseUrl: "https://auth.shop.example.com",
  onSessionExpired: () => location.assign(auth.loginUrl({ returnTo: location.href })),
});

try {
  const me = await auth.me();
} catch (error) {
  if (error instanceof AuthServiceError && error.code === "auth.rate_limited") {
    // error.retryAfterSeconds
  }
}
```

Страница приложения должна быть на домене, которому сервис входа разрешил CORS с cookie; для вызовов с сервера передайте
`credentials: "omit"` и `headers: { Cookie }`.

## NextAuth (v4 / Auth.js v5)

Вход — OIDC с realm проекта (код + PKCE), `@platform/auth-service-client/next-auth` даёт провайдер и колбэки
с обновлением access-токена. Пакет `next-auth` не нужен как зависимость.

```ts
import { authServiceProvider, authServiceCallbacks } from "@platform/auth-service-client/next-auth";

const options = { authority: "https://id.shop.example.com/realms/shop", clientId: "orders-web" };
export const { handlers, auth } = NextAuth({
  providers: [authServiceProvider(options)],
  callbacks: authServiceCallbacks(options),
});
```

Если обновить токен нельзя, в сессии `error === "RefreshTokenError"` — отправьте человека на вход.

## React

```tsx
import { AuthProvider, useAuth } from "@platform/auth-service-client/react";

<AuthProvider client={auth}><App /></AuthProvider>;

const { status, user, can, login, logout } = useAuth();
```

`status`: `loading`, `authenticated`, `unauthenticated`, `error` (сбой сети или сервиса).

## Типы

`src/types.ts` написан вручную по контрактам сервиса. После появления схемы OpenAPI его можно заменить сгенерированными
типами под теми же именами.

## Разработка

```bash
npm install
npm run type-check
npm test
npm run build
```
