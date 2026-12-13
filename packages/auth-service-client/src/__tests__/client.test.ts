import { describe, expect, it, vi } from "vitest";
import { AuthServiceError, createAuthClient, parseRetryAfter, type AuthClientOptions } from "../index.js";

type Reply = Response | Error;

const json = (body: unknown, status = 200, headers: Record<string, string> = {}) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json", ...headers } });

const ok = <T>(result: T) => json({ result, error: null, isError: false });

const fail = (
  status: number,
  code: string,
  type: string,
  behavior = "Permanent",
  headers: Record<string, string> = {},
) =>
  json(
    {
      result: null,
      error: { messages: [{ code, message: `msg ${code}`, invalidField: null }], type, behavior },
      isError: true,
      traceId: "trace-1",
    },
    status,
    headers,
  );

/** Клиент с очередью ответов: каждый вызов fetch берёт следующий. */
function setup(replies: Reply[], extra: Partial<AuthClientOptions> = {}) {
  const queue = [...replies];
  const fetchMock = vi.fn<typeof fetch>(async () => {
    const next = queue.shift();
    if (!next) {
      throw new Error("нет ответа в очереди");
    }

    if (next instanceof Error) {
      throw next;
    }

    return next;
  });
  const sleep = vi.fn(async () => undefined);
  const client = createAuthClient({ baseUrl: "https://auth.example.com/", fetch: fetchMock, sleep, ...extra });
  return { client, fetchMock, sleep };
}

const urlOf = (call: unknown[]) => String(call[0]);
const initOf = (call: unknown[]) => call[1] as RequestInit;

const me = { id: "u1", phone: null, activeMode: "customer", roles: [], availableModes: [], permissions: ["orders.view"] };
const refreshed = { accessTokenExpiresAt: "2026-12-01T10:00:00Z", changes: null };

describe("loginUrl", () => {
  it("собирает адрес входа с параметрами", () => {
    const { client } = setup([]);
    expect(client.loginUrl({ returnTo: "https://shop.example.com/x", reauth: true, app: "orders" })).toBe(
      "https://auth.example.com/auth/login?return_to=https%3A%2F%2Fshop.example.com%2Fx&reauth=true&app=orders",
    );
    expect(client.loginUrl()).toBe("https://auth.example.com/auth/login");
  });
});

describe("запросы", () => {
  it("шлёт CSRF-заголовок и cookie, возвращает result", async () => {
    const { client, fetchMock } = setup([ok(me)]);

    await expect(client.me()).resolves.toEqual(me);

    const call = fetchMock.mock.calls[0]!;
    expect(urlOf(call)).toBe("https://auth.example.com/me/");
    expect(initOf(call).credentials).toBe("include");
    expect((initOf(call).headers as Record<string, string>)["X-Requested-With"]).toBe("XMLHttpRequest");
  });

  it("тело уходит JSON-ом", async () => {
    const { client, fetchMock } = setup([ok(null)]);

    await client.switchMode("manager", "orders");

    const init = initOf(fetchMock.mock.calls[0]!);
    expect(init.method).toBe("POST");
    expect(init.body).toBe(JSON.stringify({ activeMode: "manager", app: "orders" }));
    expect((init.headers as Record<string, string>)["Content-Type"]).toBe("application/json");
  });
});

describe("ошибки", () => {
  it("разбирает единый формат: код, вид, поведение, traceId", async () => {
    const { client } = setup([fail(403, "auth.permission_missing", "AUTHORIZATION")]);

    const error = await client.me().catch((e: unknown) => e);

    expect(error).toBeInstanceOf(AuthServiceError);
    const typed = error as AuthServiceError;
    expect(typed).toMatchObject({
      status: 403,
      code: "auth.permission_missing",
      type: "AUTHORIZATION",
      behavior: "Permanent",
      traceId: "trace-1",
      message: "msg auth.permission_missing",
    });
    expect(typed.isTransient).toBe(false);
  });

  it("поле проверки данных попадает в invalidField", async () => {
    const body = {
      result: null,
      error: { messages: [{ code: "request.invalid", message: "bad", invalidField: "app" }], type: "VALIDATION", behavior: "Permanent" },
      isError: true,
    };
    const { client } = setup([json(body, 400)]);

    const error = (await client.modes().catch((e: unknown) => e)) as AuthServiceError;

    expect(error.invalidField).toBe("app");
    expect(error.type).toBe("VALIDATION");
  });

  it("ответ не в формате сервиса (прокси) приводится к ошибке по статусу", async () => {
    const { client } = setup([new Response("<html>Bad gateway</html>", { status: 503, statusText: "Service Unavailable", headers: { "X-Trace-Id": "t-9" } })]);

    const error = (await client.modes().catch((e: unknown) => e)) as AuthServiceError;

    expect(error).toMatchObject({ status: 503, code: "http.error", type: "FAILURE", behavior: "Transient", traceId: "t-9" });
    expect(error.isTransient).toBe(true);
  });

  it("сбой сети — Transient со status 0", async () => {
    const { client } = setup([new TypeError("Failed to fetch")]);

    const error = (await client.me().catch((e: unknown) => e)) as AuthServiceError;

    expect(error).toMatchObject({ status: 0, code: "network.error", behavior: "Transient" });
  });

  it("isError в теле при статусе 200 — тоже ошибка", async () => {
    const { client } = setup([
      json({ result: null, error: { messages: [{ code: "x.fail", message: "m", invalidField: null }], type: "FAILURE", behavior: "Permanent" }, isError: true }),
    ]);

    await expect(client.modes()).rejects.toMatchObject({ code: "x.fail" });
  });

  it("403 без CSRF-заголовка распознаётся по коду", async () => {
    const { client } = setup([fail(403, "auth.csrf_header_required", "AUTHORIZATION")]);

    await expect(client.switchMode("manager")).rejects.toMatchObject({ code: "auth.csrf_header_required" });
  });
});

describe("429 и Retry-After", () => {
  it("ждёт Retry-After секунд и повторяет запрос", async () => {
    const { client, fetchMock, sleep } = setup([
      fail(429, "auth.rate_limited", "RATE_LIMIT", "Transient", { "Retry-After": "3" }),
      ok(me),
    ]);

    await expect(client.me()).resolves.toEqual(me);

    expect(fetchMock).toHaveBeenCalledTimes(2);
    expect(sleep).toHaveBeenCalledWith(3000);
  });

  it("без Retry-After ждёт значение по умолчанию", async () => {
    const { client, sleep } = setup([fail(429, "auth.rate_limited", "RATE_LIMIT", "Transient"), ok(me)], {
      defaultRetryDelaySeconds: 2,
    });

    await client.me();

    expect(sleep).toHaveBeenCalledWith(2000);
  });

  it("после исчерпания попыток отдаёт ошибку 429 с retryAfterSeconds", async () => {
    const limited = () => fail(429, "auth.rate_limited", "RATE_LIMIT", "Transient", { "Retry-After": "1" });
    const { client, fetchMock } = setup([limited(), limited(), limited()], { maxRetries: 2 });

    const error = (await client.me().catch((e: unknown) => e)) as AuthServiceError;

    expect(fetchMock).toHaveBeenCalledTimes(3);
    expect(error).toMatchObject({ status: 429, code: "auth.rate_limited", type: "RATE_LIMIT", retryAfterSeconds: 1 });
    expect(error.isTransient).toBe(true);
  });

  it("слишком долгий Retry-After не ждём: ошибка сразу", async () => {
    const { client, fetchMock, sleep } = setup(
      [fail(429, "auth.rate_limited", "RATE_LIMIT", "Transient", { "Retry-After": "120" })],
      { maxRetryDelaySeconds: 30 },
    );

    await expect(client.me()).rejects.toMatchObject({ status: 429, retryAfterSeconds: 120 });
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(sleep).not.toHaveBeenCalled();
  });

  it("maxRetries 0 — без повторов", async () => {
    const { client, fetchMock } = setup([fail(429, "auth.rate_limited", "RATE_LIMIT", "Transient", { "Retry-After": "1" })], {
      maxRetries: 0,
    });

    await expect(client.me()).rejects.toMatchObject({ status: 429 });
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it("parseRetryAfter понимает секунды и HTTP-дату", () => {
    expect(parseRetryAfter("5")).toBe(5);
    expect(parseRetryAfter("Tue, 01 Dec 2026 10:00:10 GMT", () => Date.parse("2026-12-01T10:00:00Z"))).toBe(10);
    expect(parseRetryAfter("скоро")).toBeNull();
    expect(parseRetryAfter(null)).toBeNull();
  });
});

describe("refresh", () => {
  it("401: одно обновление и повтор исходного запроса", async () => {
    const { client, fetchMock } = setup([
      fail(401, "auth.token_expired", "AUTHENTICATION"),
      ok(refreshed),
      ok(me),
    ]);

    await expect(client.me()).resolves.toEqual(me);

    expect(fetchMock.mock.calls.map((call) => urlOf(call))).toEqual([
      "https://auth.example.com/me/",
      "https://auth.example.com/auth/refresh",
      "https://auth.example.com/me/",
    ]);
    expect(initOf(fetchMock.mock.calls[1]!).method).toBe("POST");
  });

  it("access_changed: после обновления сообщает, что изменилось", async () => {
    const changes = {
      addedPermissions: ["orders.manage"],
      removedPermissions: [],
      addedRoles: ["manager"],
      removedRoles: [],
      activeMode: "manager",
    };
    const onAccessChanged = vi.fn();
    const { client } = setup(
      [
        fail(401, "auth.access_changed", "AUTHENTICATION", "Permanent", { "WWW-Authenticate": 'Bearer error="invalid_token", error_description="access_changed"' }),
        ok({ accessTokenExpiresAt: "2026-12-01T10:00:00Z", changes }),
        ok(me),
      ],
      { onAccessChanged },
    );

    await client.me();

    expect(onAccessChanged).toHaveBeenCalledWith(changes);
  });

  it("refresh не принят: сессия закончилась, вызывается onSessionExpired, повтора нет", async () => {
    const onSessionExpired = vi.fn();
    const { client, fetchMock } = setup(
      [fail(401, "auth.token_expired", "AUTHENTICATION"), fail(401, "auth.session.missing", "AUTHENTICATION")],
      { onSessionExpired },
    );

    const error = (await client.request("/me/orders").catch((e: unknown) => e)) as AuthServiceError;

    expect(error).toMatchObject({ status: 401, code: "auth.session.missing" });
    expect(onSessionExpired).toHaveBeenCalledTimes(1);
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });

  it("me() у анонима: onSessionExpired не вызывается (это «не вошёл», а не конец сессии)", async () => {
    const onSessionExpired = vi.fn();
    const { client } = setup(
      [fail(401, "auth.token_expired", "AUTHENTICATION"), fail(401, "auth.session.missing", "AUTHENTICATION")],
      { onSessionExpired },
    );

    await expect(client.me()).rejects.toMatchObject({ status: 401 });
    expect(onSessionExpired).not.toHaveBeenCalled();
  });

  it("после обновления снова 401 — ошибка, второго обновления нет", async () => {
    const { client, fetchMock } = setup([
      fail(401, "auth.token_invalid", "AUTHENTICATION"),
      ok(refreshed),
      fail(401, "auth.token_invalid", "AUTHENTICATION"),
    ]);

    await expect(client.me()).rejects.toMatchObject({ status: 401 });
    expect(fetchMock).toHaveBeenCalledTimes(3);
  });

  it("параллельные 401 делят один refresh", async () => {
    let refreshCalls = 0;
    const seenByUrl = new Map<string, number>();
    const fetchMock = vi.fn<typeof fetch>(async (input) => {
      const url = String(input);
      if (url.endsWith("/auth/refresh")) {
        refreshCalls++;
        return ok(refreshed);
      }

      // первый заход каждого запроса — 401, после обновления — успех
      const seen = (seenByUrl.get(url) ?? 0) + 1;
      seenByUrl.set(url, seen);
      return seen <= 1 ? fail(401, "auth.token_expired", "AUTHENTICATION") : ok(url.endsWith("/auth/modes") ? [] : me);
    });
    const client = createAuthClient({ baseUrl: "https://auth.example.com", fetch: fetchMock });

    await Promise.all([client.me(), client.modes()]);

    expect(refreshCalls).toBe(1);
  });

  it("refresh() напрямую возвращает срок и изменения", async () => {
    const { client } = setup([ok(refreshed)]);

    await expect(client.refresh()).resolves.toEqual(refreshed);
  });

  it("429 на самом refresh тоже повторяется", async () => {
    const { client, fetchMock, sleep } = setup([
      fail(429, "auth.rate_limited", "RATE_LIMIT", "Transient", { "Retry-After": "2" }),
      ok(refreshed),
    ]);

    await client.refresh();

    expect(fetchMock).toHaveBeenCalledTimes(2);
    expect(sleep).toHaveBeenCalledWith(2000);
  });
});

describe("logout", () => {
  it("POST /auth/logout с CSRF-заголовком", async () => {
    const { client, fetchMock } = setup([ok(null)]);

    await client.logout();

    const call = fetchMock.mock.calls[0]!;
    expect(urlOf(call)).toBe("https://auth.example.com/auth/logout");
    expect(initOf(call).method).toBe("POST");
    expect((initOf(call).headers as Record<string, string>)["X-Requested-With"]).toBe("XMLHttpRequest");
  });

  it("401 (сессии уже нет) — не ошибка, refresh не запускается", async () => {
    const { client, fetchMock } = setup([fail(401, "auth.unauthorized", "AUTHENTICATION")]);

    await expect(client.logout()).resolves.toEqual({ redirectTo: null });
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it("вход через вход сотрудников: адрес выхода из ответа — браузер переходит на него, результат его тоже содержит", async () => {
    const assign = vi.fn();
    vi.stubGlobal("window", { location: { assign } });
    const { client } = setup([ok({ redirectTo: "https://id.example.com/realms/shop/protocol/openid-connect/logout?id_token_hint=x" })]);

    await expect(client.logout()).resolves.toEqual({ redirectTo: "https://id.example.com/realms/shop/protocol/openid-connect/logout?id_token_hint=x" });
    expect(assign).toHaveBeenCalledWith("https://id.example.com/realms/shop/protocol/openid-connect/logout?id_token_hint=x");
    vi.unstubAllGlobals();
  });

  it("другая ошибка пробрасывается", async () => {
    const { client } = setup([fail(500, "server.error", "FAILURE")]);

    await expect(client.logout()).rejects.toMatchObject({ status: 500, code: "server.error" });
  });
});

describe("подтверждение действия (step-up)", () => {
  const stepUpReply = (level = "recent") =>
    json(
      {
        result: null,
        error: {
          messages: [{ code: "auth.step_up_required", message: "Подтвердите вход", invalidField: null }],
          type: "AUTHENTICATION",
          behavior: "Permanent",
          details: { level, maxAgeSeconds: 300 },
        },
        isError: true,
        traceId: "trace-1",
      },
      401,
      { "WWW-Authenticate": 'Bearer error="insufficient_user_authentication", max_age="300"' },
    );

  it("401 auth.step_up_required: токен не обновляется, запрос не повторяется, вызван onStepUpRequired", async () => {
    const onStepUpRequired = vi.fn();
    const { client, fetchMock } = setup([stepUpReply("second-factor")], { onStepUpRequired });

    const error = await client.request("/api/orders/1/cancel", { method: "POST" }).catch((caught: unknown) => caught);

    expect(error).toBeInstanceOf(AuthServiceError);
    expect((error as AuthServiceError).code).toBe("auth.step_up_required");
    expect((error as AuthServiceError).stepUp).toEqual({ level: "second-factor", maxAgeSeconds: 300 });
    expect(fetchMock).toHaveBeenCalledTimes(1); // ни refresh, ни повтор
    expect(onStepUpRequired).toHaveBeenCalledWith({ level: "second-factor", maxAgeSeconds: 300 }, error);
  });

  it("не считает это концом сессии: onSessionExpired не вызывается", async () => {
    const onSessionExpired = vi.fn();
    const { client } = setup([stepUpReply()], { onSessionExpired });

    await expect(client.request("/api/orders/1/cancel", { method: "POST" })).rejects.toBeInstanceOf(AuthServiceError);

    expect(onSessionExpired).not.toHaveBeenCalled();
  });

  it("подписчики (React-обвязка) получают запрос, отписка работает", async () => {
    const { client } = setup([stepUpReply(), stepUpReply()]);
    const listener = vi.fn();
    const unsubscribe = client.subscribeStepUp(listener);

    await client.request("/x").catch(() => undefined);
    unsubscribe();
    await client.request("/x").catch(() => undefined);

    expect(listener).toHaveBeenCalledTimes(1);
  });

  it("обычный 401 по-прежнему обновляет токен и повторяет запрос", async () => {
    const { client, fetchMock } = setup([fail(401, "auth.token_expired", "AUTHENTICATION"), ok(refreshed), ok({ done: true })]);

    await expect(client.request("/x")).resolves.toEqual({ done: true });
    expect(fetchMock).toHaveBeenCalledTimes(3);
  });

  it("loginUrl: reauth и level уходят в адрес входа", () => {
    const { client } = setup([]);
    expect(client.loginUrl({ returnTo: "https://shop.example.com/orders", reauth: true, level: "second-factor" })).toBe(
      "https://auth.example.com/auth/login?return_to=https%3A%2F%2Fshop.example.com%2Forders&reauth=true&level=second-factor",
    );
    // level без reauth: подтверждение всегда повторный вход
    expect(client.loginUrl({ level: "recent" })).toBe("https://auth.example.com/auth/login?reauth=true&level=recent");
  });

  it("stepUp у других ошибок — null", async () => {
    const { client } = setup([fail(403, "auth.permission_missing", "AUTHORIZATION")]);
    const error = (await client.request("/x").catch((caught: unknown) => caught)) as AuthServiceError;
    expect(error.stepUp).toBeNull();
  });
});
