import { describe, expect, it, vi } from "vitest";
import { authServiceCallbacks, authServiceProvider, refreshAccessToken } from "../next-auth.js";

const options = { authority: "https://id.example.com/realms/shop/", clientId: "orders-web", now: () => 1000 };

const tokenResponse = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

describe("authServiceProvider", () => {
  it("OIDC с PKCE; публичный клиент — без секрета", () => {
    const provider = authServiceProvider({ ...options, app: "orders" });

    expect(provider).toMatchObject({
      id: "auth-service",
      type: "oidc",
      issuer: "https://id.example.com/realms/shop",
      clientId: "orders-web",
      checks: ["pkce", "state"],
      client: { token_endpoint_auth_method: "none" },
      authorization: { params: { scope: "openid", app: "orders" } },
    });
  });

  it("с секретом — client_secret_post", () => {
    expect(authServiceProvider({ ...options, clientSecret: "s" }).client.token_endpoint_auth_method).toBe(
      "client_secret_post",
    );
  });
});

describe("callbacks.jwt", () => {
  it("при входе кладёт токены из account", async () => {
    const { jwt } = authServiceCallbacks(options);

    const token = await jwt({
      token: {},
      account: { access_token: "a", refresh_token: "r", expires_at: 2000 },
    });

    expect(token).toMatchObject({ accessToken: "a", refreshToken: "r", expiresAt: 2000 });
  });

  it("пока токен жив, не ходит в сеть", async () => {
    const fetchMock = vi.fn<typeof fetch>();
    const { jwt } = authServiceCallbacks({ ...options, fetch: fetchMock });
    const token = { accessToken: "a", refreshToken: "r", expiresAt: 2000 };

    expect(await jwt({ token })).toBe(token);
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("близко к истечению обновляет токены и сохраняет новый refresh", async () => {
    const fetchMock = vi.fn<typeof fetch>(async () =>
      tokenResponse({ access_token: "a2", refresh_token: "r2", expires_in: 300 }),
    );
    const { jwt } = authServiceCallbacks({ ...options, fetch: fetchMock });

    const token = await jwt({ token: { accessToken: "a", refreshToken: "r", expiresAt: 1010 } });

    expect(token).toMatchObject({ accessToken: "a2", refreshToken: "r2", expiresAt: 1300 });
    const [url, init] = fetchMock.mock.calls[0]!;
    expect(String(url)).toBe("https://id.example.com/realms/shop/protocol/openid-connect/token");
    expect(String((init as RequestInit).body)).toContain("grant_type=refresh_token");
  });

  it("refresh отклонён (invalid_grant) — error в токене, дальше не пытается", async () => {
    const fetchMock = vi.fn<typeof fetch>(async () => tokenResponse({ error: "invalid_grant" }, 400));
    const { jwt } = authServiceCallbacks({ ...options, fetch: fetchMock });

    const failed = await jwt({ token: { accessToken: "a", refreshToken: "r", expiresAt: 900 } });
    expect(failed.error).toBe("RefreshTokenError");

    await jwt({ token: failed });
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it("сбой сети не ломает токен", async () => {
    const token = { accessToken: "a", refreshToken: "r", expiresAt: 900 };
    const fetchMock = vi.fn<typeof fetch>(async () => {
      throw new TypeError("offline");
    });

    expect(await refreshAccessToken(token, { ...options, fetch: fetchMock })).toBe(token);
  });
});

describe("callbacks.session", () => {
  it("отдаёт accessToken и error в сессию", async () => {
    const { session } = authServiceCallbacks(options);

    const result = await session({ session: { user: "u" }, token: { accessToken: "a", error: "RefreshTokenError" } });

    expect(result).toMatchObject({ accessToken: "a", error: "RefreshTokenError" });
  });
});

describe("refreshAccessToken: сбои и параллельные вызовы", () => {
  const stale = { accessToken: "old", refreshToken: "r1", expiresAt: 1 };

  it("5xx и 429 не заканчивают сессию: токен остаётся прежним", async () => {
    for (const status of [429, 500, 503]) {
      const fetch = vi.fn(async () => new Response("<html>", { status }));
      expect(await refreshAccessToken({ ...stale }, { ...options, fetch })).toEqual(stale);
    }
  });

  it("invalid_grant (400) — конец сессии", async () => {
    const fetch = vi.fn(async () => tokenResponse({ error: "invalid_grant" }, 400));
    expect((await refreshAccessToken({ ...stale }, { ...options, fetch })).error).toBe("RefreshTokenError");
  });

  it("параллельные вызовы с одним refresh-токеном обновляют токен один раз", async () => {
    const fetch = vi.fn(async () => tokenResponse({ access_token: "new", refresh_token: "r2", expires_in: 300 }));
    const results = await Promise.all([
      refreshAccessToken({ ...stale }, { ...options, fetch }),
      refreshAccessToken({ ...stale }, { ...options, fetch }),
      refreshAccessToken({ ...stale }, { ...options, fetch }),
    ]);
    expect(fetch).toHaveBeenCalledTimes(1);
    expect(results.every((result) => result.accessToken === "new")).toBe(true);
  });
});
