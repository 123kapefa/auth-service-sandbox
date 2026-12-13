// Страница первичной настройки (16.1.1, ADR 0035) — обычный HTML и js без сборки в src/AuthService.Api (отдаёт сервис по /setup/). Здесь — её поведение в jsdom:
// сервис подставлен функцией fetch. Живая страница на настоящем стенде — scripts/keycloak/check-first-setup.sh.
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import pageHtml from "../../../../src/AuthService.Api/Setup/page.html?raw";
import setupScript from "../../../../src/AuthService.Api/wwwroot/setup/setup.js?raw";

type FetchCall = { url: string; init?: RequestInit };

interface FakeResponse {
  status: number;
  body?: unknown;
  headers?: Record<string, string>;
}

let calls: FetchCall[] = [];
let navigations: string[] = [];

function respond({ status, body, headers }: FakeResponse): Response {
  return new Response(body === undefined ? null : JSON.stringify(body), { status, headers });
}

/** Запускает страницу: state — ответ на GET /auth/first-setup, answers — ответы на отправку формы по очереди. */
async function open(state: FakeResponse, ...answers: (FakeResponse | "network-error")[]) {
  calls = [];
  navigations = [];
  const queue = [...answers];
  const fetchMock = vi.fn((url: string, init?: RequestInit) => {
    calls.push({ url, init });
    if (!init?.method || init.method === "GET") {
      return Promise.resolve(respond(state));
    }
    const next = queue.shift();
    if (next === undefined) {
      return Promise.reject(new Error("неожиданная отправка"));
    }
    return next === "network-error"
      ? Promise.reject(new TypeError("Failed to fetch"))
      : Promise.resolve(respond(next));
  });
  vi.stubGlobal("fetch", fetchMock);
  Object.assign(window, { setupNavigate: (url: string) => navigations.push(url) });

  document.body.innerHTML = (/<body[^>]*>([\s\S]*)<\/body>/.exec(pageHtml)?.[1] ?? "").replace(
    /<script[^>]*><\/script>/,
    "",
  );
  new Function(setupScript)();
  await flush();
}

function el(id: string): HTMLElement {
  const found = document.getElementById(id);
  if (!found) {
    throw new Error(`На странице нет элемента ${id}`);
  }
  return found;
}

function postCall(): FetchCall {
  const found = calls.find((call) => call.init?.method === "POST");
  if (!found) {
    throw new Error("Форма ничего не отправила");
  }
  return found;
}

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));

function field(id: string): HTMLInputElement {
  return document.getElementById(id) as HTMLInputElement;
}

function fill(values: Partial<Record<"code" | "email" | "phone" | "password" | "repeat", string>>) {
  for (const [id, value] of Object.entries(values)) {
    field(id).value = value;
  }
}

async function submit() {
  (el("form") as HTMLFormElement).dispatchEvent(new Event("submit", { cancelable: true }));
  await flush();
}

const errorText = (id: string) => {
  const box = el(`error-${id}`);
  return box.hidden ? null : box.textContent;
};

const validForm = {
  code: "ABCDE-FGHJK",
  email: "owner@example.com",
  password: "Correct-Horse-Battery-9",
  repeat: "Correct-Horse-Battery-9",
};

const failure = (
  status: number,
  code: string,
  message: string,
  invalidField?: string,
): FakeResponse => ({
  status,
  body: { isError: true, error: { messages: [{ code, message, invalidField }] } },
});

describe("страница первичной настройки", () => {
  beforeEach(() => {
    vi.unstubAllGlobals();
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    document.body.innerHTML = "";
  });

  it("спрашивает сервис при открытии и остаётся, пока настройка открыта", async () => {
    await open({ status: 200, body: { result: { open: true } } });

    expect(calls[0]?.url).toBe("/auth/first-setup");
    expect(navigations).toEqual([]);
    expect(el("form-view").hidden).toBe(false);
  });

  it("вход сотрудников: «защиты владельца» нет, отправляется без неё", async () => {
    await open(
      { status: 200, body: { result: { open: true, staff: true } } },
      { status: 200, body: { result: {} } },
    );

    expect(el("protect").closest(".field")?.hasAttribute("hidden")).toBe(true);
    fill(validForm);
    await submit();
    expect(JSON.parse(postCall().init?.body as string).protectOwner).toBeNull();
  });

  it("настройка закрыта (404) — уводит на обычный вход", async () => {
    await open({ status: 404 });

    expect(navigations).toEqual(["/auth/login"]);
  });

  it("пароли не совпадают — ошибка у поля, ничего не отправлено", async () => {
    await open({ status: 200 });
    fill({ ...validForm, repeat: "другой-пароль-123" });

    await submit();

    expect(errorText("repeat")).toBe("Пароли не совпадают.");
    expect(calls.filter((call) => call.init?.method === "POST")).toHaveLength(0);
  });

  it("успех — отправляет данные как нужно сервису и показывает ссылку на вход", async () => {
    await open(
      { status: 200 },
      {
        status: 200,
        body: { result: { userId: "u", login: "owner@example.com", ownerProtected: true } },
      },
    );
    fill({ ...validForm, phone: "" });

    await submit();

    const post = postCall();
    expect(post.url).toBe("/auth/first-setup");
    expect(post.init?.headers).toMatchObject({
      "Content-Type": "application/json",
      "X-Requested-With": "XMLHttpRequest",
    });
    expect(JSON.parse(post.init?.body as string)).toEqual({
      code: "ABCDE-FGHJK",
      email: "owner@example.com",
      phone: null,
      password: "Correct-Horse-Battery-9",
      protectOwner: true,
    });
    expect(el("form-view").hidden).toBe(true);
    expect(el("done-view").hidden).toBe(false);
    expect(el("go").getAttribute("href")).toBe("/auth/login?return_to=/admin/");
  });

  it("галочка «Защитить владельца» уходит как есть", async () => {
    await open({ status: 200 }, { status: 200, body: { result: {} } });
    fill(validForm);
    field("protect").checked = false;

    await submit();

    const post = postCall();
    expect(JSON.parse(post.init?.body as string).protectOwner).toBe(false);
  });

  it("неверный код — сообщение у поля кода, форма остаётся и снова доступна", async () => {
    await open({ status: 200 }, failure(403, "first_setup.code_rejected", "Код не подошёл."));
    fill(validForm);

    await submit();

    expect(errorText("code")).toBe("Код не подошёл.");
    expect(field("code").getAttribute("aria-invalid")).toBe("true");
    expect(document.activeElement).toBe(field("code")); // фокус — на поле с ошибкой
    expect(el("form-view").hidden).toBe(false);
    expect((el("submit") as HTMLButtonElement).disabled).toBe(false);
  });

  it.each([
    ["first_setup.password_rejected", "password"],
    ["first_setup.contact_taken", "email"],
  ])("%s — сообщение у поля %s", async (code, id) => {
    await open({ status: 200 }, failure(400, code, "Текст ошибки."));
    fill(validForm);

    await submit();

    expect(errorText(id)).toBe("Текст ошибки.");
  });

  it("ошибка проверки с названием поля — у этого поля (регистр не важен)", async () => {
    await open({ status: 200 }, failure(400, "invalid.format", "Почта указана неверно.", "Email"));
    fill(validForm);

    await submit();

    expect(errorText("email")).toBe("Почта указана неверно.");
  });

  it("ошибка без поля — общее сообщение над кнопкой", async () => {
    await open(
      { status: 200 },
      failure(500, "first_setup.second_factor_not_enabled", "Не удалось включить второй фактор."),
    );
    fill(validForm);

    await submit();

    expect(errorText("form")).toBe("Не удалось включить второй фактор.");
  });

  it("слишком много попыток (429) — понятное сообщение со временем", async () => {
    await open({ status: 200 }, { status: 429, headers: { "Retry-After": "1800" } });
    fill(validForm);

    await submit();

    expect(errorText("form")).toBe("Слишком много попыток. Повторите через 30 мин.");
  });

  it("нет связи — сообщение, форма снова доступна", async () => {
    await open({ status: 200 }, "network-error");
    fill(validForm);

    await submit();

    expect(errorText("form")).toBe("Нет связи с сервисом. Повторите попытку.");
    expect((el("submit") as HTMLButtonElement).disabled).toBe(false);
  });

  it("настройку закрыли, пока форма была открыта — уводит на обычный вход", async () => {
    await open({ status: 200 }, failure(404, "first_setup.closed", "Страница не найдена."));
    fill(validForm);

    await submit();

    expect(navigations).toEqual(["/auth/login"]);
  });

  it("после ошибки следующая отправка очищает прежние сообщения", async () => {
    await open({ status: 200 }, failure(403, "first_setup.code_rejected", "Код не подошёл."), {
      status: 200,
      body: { result: {} },
    });
    fill(validForm);
    await submit();
    expect(errorText("code")).not.toBeNull();

    await submit();

    expect(errorText("code")).toBeNull();
    expect(el("done-view").hidden).toBe(false);
  });
});
