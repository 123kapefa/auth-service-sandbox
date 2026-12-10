import { QueryClient } from "@tanstack/react-query";
import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { toast } from "sonner";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type * as ExternalLoginModule from "@/entities/external-login";
import { type ExternalLoginProvider } from "@/entities/external-login";
import { EnvelopeError } from "@/shared/api";
import { renderWithProviders } from "@/test/render";
import { esiaSchema } from "../model/esia-schema";
import { CheckEsiaButton } from "../ui/check-esia-button";
import { ConfigureEsiaButton } from "../ui/configure-esia-button";
import { ToggleEsiaButton } from "../ui/toggle-esia-button";

vi.mock("sonner", () => ({ toast: { success: vi.fn(), error: vi.fn() } }));

const saveEsia = vi.hoisted(() => vi.fn());
const checkEsia = vi.hoisted(() => vi.fn());
vi.mock("@/entities/external-login", async (original) => {
  const actual = await original<typeof ExternalLoginModule>();
  return { ...actual, externalLoginApi: { ...actual.externalLoginApi, saveEsia, checkEsia } };
});

const TOKEN = "signer-token-0123456789";
const HASH = "AB".repeat(32);

const fresh: ExternalLoginProvider = {
  alias: "esia",
  configured: false,
  enabled: false,
  clientId: null,
  secretSet: false,
  secretHint: null,
  secretUpdatedAt: null,
  callbackUrl: "https://kc.example.com/realms/shop/broker/esia/endpoint",
  signerUrl: null,
  certificateHash: null,
  environment: null,
  signerTokenSet: false,
  checkedAt: null,
};

const configured: ExternalLoginProvider = {
  ...fresh,
  configured: true,
  clientId: "MYSYS",
  signerUrl: "https://signer.example.com/sign",
  certificateHash: HASH,
  environment: "test",
  signerTokenSet: true,
};

const valid = (configuredAlready: boolean, values: Record<string, string | boolean>) =>
  esiaSchema(configuredAlready).safeParse({
    clientId: "",
    environment: "",
    signerUrl: "",
    signerToken: "",
    removeSignerToken: false,
    certificateHash: "",
    ...values,
  }).success;

describe("правила формы Госуслуг — как на сервере", () => {
  it("первое сохранение: нужны мнемоника, среда, адрес и хэш; токен необязателен", () => {
    const all = {
      clientId: "MYSYS",
      environment: "test",
      signerUrl: "https://s.example.com/sign",
      certificateHash: HASH,
    };
    expect(valid(false, all)).toBe(true);
    for (const missing of ["clientId", "environment", "signerUrl", "certificateHash"]) {
      expect(valid(false, { ...all, [missing]: "" }), missing).toBe(false);
    }
  });

  it("у настроенного пустые поля — «не менять»", () => {
    expect(valid(true, {})).toBe(true);
  });

  it("адрес: https/http без логина, параметров и фрагмента", () => {
    expect(valid(true, { signerUrl: "https://s.example.com/sign" })).toBe(true);
    expect(valid(true, { signerUrl: "http://10.0.0.5:8080/sign" })).toBe(true);
    for (const bad of [
      "ftp://s/x",
      "not a url",
      "https://u:p@s.example.com/",
      "https://s.example.com/?k=v",
      "https://s.example.com/#f",
      "file:///etc/passwd",
    ]) {
      expect(valid(true, { signerUrl: bad }), bad).toBe(false);
    }
  });

  it("хэш: 64 или 128 шестнадцатеричных; среда: test или prod", () => {
    expect(valid(true, { certificateHash: "ab".repeat(32) })).toBe(true);
    expect(valid(true, { certificateHash: "CD".repeat(64) })).toBe(true);
    expect(valid(true, { certificateHash: "AB".repeat(31) })).toBe(false);
    expect(valid(true, { certificateHash: "zz".repeat(32) })).toBe(false);
    expect(valid(true, { environment: "prod" })).toBe(true);
    expect(valid(true, { environment: "staging" })).toBe(false);
  });

  it("токен: 16–500 без пробелов и «${»; «задать» вместе с «удалить» — ошибка", () => {
    expect(valid(true, { signerToken: "1234567890123456" })).toBe(true);
    expect(valid(true, { signerToken: "123456789012345" })).toBe(false);
    expect(valid(true, { signerToken: "a".repeat(501) })).toBe(false);
    expect(valid(true, { signerToken: "has space inside!!!" })).toBe(false);
    expect(valid(true, { signerToken: "${vault.key}1234567890" })).toBe(false);
    expect(valid(true, { signerToken: "1234567890123456", removeSignerToken: true })).toBe(false);
    expect(valid(true, { removeSignerToken: true })).toBe(true);
  });
});

describe("ConfigureEsiaButton", () => {
  beforeEach(() => {
    saveEsia
      .mockReset()
      .mockImplementation(() => Promise.resolve({ ...configured, signerTokenSet: true }));
    vi.mocked(toast.error).mockClear();
  });

  it("токен — password без автозаполнения; первое сохранение отправляет все поля", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ConfigureEsiaButton provider={fresh} />);

    await user.click(screen.getByRole("button", { name: "Настроить" }));
    const token = screen.getByLabelText("Токен сервиса подписи");
    expect(token).toHaveAttribute("type", "password");
    expect(token).toHaveAttribute("autocomplete", "new-password");
    await user.type(screen.getByLabelText("Мнемоника системы"), " MYSYS ");
    await user.selectOptions(screen.getByLabelText("Среда ЕСИА"), "test");
    await user.type(
      screen.getByLabelText("Адрес сервиса подписи"),
      "https://signer.example.com/sign",
    );
    await user.type(token, TOKEN);
    await user.type(screen.getByLabelText(/Хэш сертификата/), HASH);
    await user.click(screen.getByRole("button", { name: "Сохранить" }));

    expect(saveEsia).toHaveBeenCalledWith({
      clientId: "MYSYS",
      environment: "test",
      signerUrl: "https://signer.example.com/sign",
      signerToken: TOKEN,
      removeSignerToken: undefined,
      certificateHash: HASH,
    });
  });

  it("первое сохранение без хэша не уходит на сервер", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ConfigureEsiaButton provider={fresh} />);

    await user.click(screen.getByRole("button", { name: "Настроить" }));
    await user.type(screen.getByLabelText("Мнемоника системы"), "MYSYS");
    await user.selectOptions(screen.getByLabelText("Среда ЕСИА"), "prod");
    await user.type(
      screen.getByLabelText("Адрес сервиса подписи"),
      "https://signer.example.com/sign",
    );
    await user.click(screen.getByRole("button", { name: "Сохранить" }));

    expect(await screen.findByText("Нужен хэш сертификата")).toBeInTheDocument();
    expect(saveEsia).not.toHaveBeenCalled();
  });

  it("у настроенного: поля заполнены, токен пуст и не отправляется, «удалить токен» — отдельным флагом", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ConfigureEsiaButton provider={configured} />);

    await user.click(screen.getByRole("button", { name: "Изменить" }));
    expect(screen.getByLabelText("Мнемоника системы")).toHaveValue("MYSYS");
    expect(screen.getByLabelText("Среда ЕСИА")).toHaveValue("test");
    expect(screen.getByLabelText("Токен сервиса подписи")).toHaveValue("");
    await user.click(screen.getByLabelText("Удалить прежний токен"));
    await user.click(screen.getByRole("button", { name: "Сохранить" }));

    expect(saveEsia).toHaveBeenCalledWith(
      expect.objectContaining({ signerToken: undefined, removeSignerToken: true }),
    );
  });

  it("токен вместе с «удалить токен» — ошибка в форме, на сервер не уходит", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ConfigureEsiaButton provider={configured} />);

    await user.click(screen.getByRole("button", { name: "Изменить" }));
    await user.type(screen.getByLabelText("Токен сервиса подписи"), TOKEN);
    await user.click(screen.getByLabelText("Удалить прежний токен"));
    await user.click(screen.getByRole("button", { name: "Сохранить" }));

    expect(await screen.findByText(/не оба сразу/)).toBeInTheDocument();
    expect(saveEsia).not.toHaveBeenCalled();
  });

  it("после сохранения токена нет ни в кэше мутаций, ни в кэше запросов, ни в поле", async () => {
    const queryClient = new QueryClient();
    const user = userEvent.setup();
    renderWithProviders(<ConfigureEsiaButton provider={configured} />, queryClient);

    await user.click(screen.getByRole("button", { name: "Изменить" }));
    await user.type(screen.getByLabelText("Токен сервиса подписи"), TOKEN);
    await user.click(screen.getByRole("button", { name: "Сохранить" }));

    await waitFor(() => expect(saveEsia).toHaveBeenCalled());
    await waitFor(() => expect(queryClient.getMutationCache().getAll()).toHaveLength(0));
    expect(
      JSON.stringify(
        queryClient
          .getQueryCache()
          .getAll()
          .map((query) => query.state.data),
      ),
    ).not.toContain(TOKEN);
    // Окно закрылось: поля с токеном в странице больше нет.
    expect(screen.queryByLabelText("Токен сервиса подписи")).not.toBeInTheDocument();
    expect(document.querySelector("input[type=password]")).toBeNull();
  });

  it("закрытие без сохранения убирает поле с токеном из страницы, а повторное открытие — пустое", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ConfigureEsiaButton provider={configured} />);

    await user.click(screen.getByRole("button", { name: "Изменить" }));
    await user.type(screen.getByLabelText("Токен сервиса подписи"), TOKEN);
    await user.click(screen.getByRole("button", { name: "Отмена" }));

    expect(document.querySelector("input[type=password]")).toBeNull();
    await user.click(screen.getByRole("button", { name: "Изменить" }));
    expect(screen.getByLabelText("Токен сервиса подписи")).toHaveValue("");
  });

  it("после сохранения список обновляется (invalidate)", async () => {
    const queryClient = new QueryClient();
    const invalidate = vi.spyOn(queryClient, "invalidateQueries");
    const user = userEvent.setup();
    renderWithProviders(<ConfigureEsiaButton provider={configured} />, queryClient);

    await user.click(screen.getByRole("button", { name: "Изменить" }));
    await user.click(screen.getByRole("button", { name: "Сохранить" }));

    await waitFor(() => expect(invalidate).toHaveBeenCalledWith({ queryKey: ["external-login"] }));
  });

  it("адрес на другом хосте при заданном токене — предупреждение до отправки; с «удалить токен» — нет", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ConfigureEsiaButton provider={configured} />);

    await user.click(screen.getByRole("button", { name: "Изменить" }));
    expect(screen.queryByText(/прежний токен к нему не пойдёт/)).not.toBeInTheDocument();
    await user.clear(screen.getByLabelText("Адрес сервиса подписи"));
    await user.type(
      screen.getByLabelText("Адрес сервиса подписи"),
      "https://other.example.com/sign",
    );
    expect(screen.getByText(/прежний токен к нему не пойдёт/)).toBeInTheDocument();
    await user.click(screen.getByLabelText("Удалить прежний токен"));
    expect(screen.queryByText(/прежний токен к нему не пойдёт/)).not.toBeInTheDocument();
  });

  it("ошибка сохранения: окно остаётся, токена нет в уведомлении", async () => {
    saveEsia.mockRejectedValue(
      new EnvelopeError(
        {
          type: "VALIDATION",
          messages: [{ code: "externalLogin.invalid", message: "Адрес не принят." }],
        },
        400,
      ),
    );
    const user = userEvent.setup();
    renderWithProviders(<ConfigureEsiaButton provider={configured} />);

    await user.click(screen.getByRole("button", { name: "Изменить" }));
    await user.type(screen.getByLabelText("Токен сервиса подписи"), TOKEN);
    await user.click(screen.getByRole("button", { name: "Сохранить" }));

    await waitFor(() => expect(toast.error).toHaveBeenCalled());
    expect(screen.getByLabelText("Мнемоника системы")).toHaveValue("MYSYS");
    expect(JSON.stringify(vi.mocked(toast.error).mock.calls)).not.toContain(TOKEN);
  });
});

describe("CheckEsiaButton", () => {
  beforeEach(() => checkEsia.mockReset());

  it("не настроен — проверять нечего", () => {
    renderWithProviders(<CheckEsiaButton provider={fresh} />);

    expect(screen.getByRole("button", { name: "Проверить подключение" })).toBeDisabled();
  });

  it("успех: окно «Проверка пройдена» с тремя шагами и напоминанием, что настоящий вход — отдельно", async () => {
    checkEsia.mockResolvedValue({
      ok: true,
      checkedAt: "2026-12-10T10:00:00Z",
      steps: [
        { id: "signer", status: "ok", message: "Сервис подписи ответил." },
        { id: "signature", status: "ok", message: "Подпись — открепленная CMS." },
        {
          id: "certificate",
          status: "ok",
          message: "Сертификат действует, хэш совпал с введённым.",
        },
      ],
    });
    const user = userEvent.setup();
    renderWithProviders(<CheckEsiaButton provider={configured} />);

    await user.click(screen.getByRole("button", { name: "Проверить подключение" }));

    const dialog = await screen.findByRole("dialog");
    expect(within(dialog).getByText("Проверка пройдена")).toBeInTheDocument();
    expect(within(dialog).getAllByText("✓")).toHaveLength(3);
    expect(within(dialog).getAllByText("Пройден:")).toHaveLength(3);
    expect(within(dialog).getByText(/покажет только настоящий вход/)).toBeInTheDocument();
  });

  it("провал: показывает проваленный шаг и сообщение", async () => {
    checkEsia.mockResolvedValue({
      ok: false,
      checkedAt: null,
      steps: [
        { id: "signer", status: "ok", message: "Сервис подписи ответил." },
        {
          id: "signature",
          status: "failed",
          message: "Ответ сервиса подписи — не подпись CMS в base64.",
        },
      ],
    });
    const user = userEvent.setup();
    renderWithProviders(<CheckEsiaButton provider={configured} />);

    await user.click(screen.getByRole("button", { name: "Проверить подключение" }));

    const dialog = await screen.findByRole("dialog");
    expect(within(dialog).getByText("Проверка не пройдена")).toBeInTheDocument();
    expect(within(dialog).getByText("✗")).toBeInTheDocument();
    expect(within(dialog).getByText("Не пройден:")).toBeInTheDocument();
    expect(within(dialog).getByText(/не подпись CMS/)).toBeInTheDocument();
  });
});

describe("ToggleEsiaButton", () => {
  beforeEach(() => saveEsia.mockReset().mockImplementation(() => Promise.resolve(configured)));

  it("ненастроенные нельзя включить", () => {
    renderWithProviders(<ToggleEsiaButton provider={fresh} />);

    expect(screen.getByRole("button", { name: "Включить без проверки" })).toBeDisabled();
  });

  it("у недоступной кнопки есть пояснение для скринридера", () => {
    renderWithProviders(<ToggleEsiaButton provider={fresh} />);

    expect(
      screen.getByRole("button", { name: "Включить без проверки" }),
    ).toHaveAccessibleDescription(/Сначала настройте Госуслуги/);
  });

  it("проверка пройдена — «Включить» сразу", async () => {
    const user = userEvent.setup();
    renderWithProviders(
      <ToggleEsiaButton provider={{ ...configured, checkedAt: "2026-12-10T10:00:00Z" }} />,
    );

    await user.click(screen.getByRole("button", { name: "Включить" }));

    expect(saveEsia).toHaveBeenCalledWith({ enabled: true, skipCheck: undefined });
  });

  it("проверки нет — только «Включить без проверки», после предупреждения и с явным обходом", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ToggleEsiaButton provider={configured} />);

    expect(screen.queryByRole("button", { name: "Включить" })).not.toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Включить без проверки" }));
    expect(saveEsia).not.toHaveBeenCalled();
    const dialog = screen.getByRole("dialog");
    expect(within(dialog).getByText(/записывается в журнал/)).toBeInTheDocument();
    await user.click(within(dialog).getByRole("button", { name: "Включить без проверки" }));

    expect(saveEsia).toHaveBeenCalledWith({ enabled: true, skipCheck: true });
  });

  it("включённый — выключается после подтверждения", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ToggleEsiaButton provider={{ ...configured, enabled: true }} />);

    await user.click(screen.getByRole("button", { name: "Выключить" }));
    expect(saveEsia).not.toHaveBeenCalled();
    await user.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Выключить" }));

    expect(saveEsia).toHaveBeenCalledWith({ enabled: false, skipCheck: undefined });
  });
});
