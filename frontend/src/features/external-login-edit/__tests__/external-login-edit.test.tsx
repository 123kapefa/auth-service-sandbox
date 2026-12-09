import { QueryClient } from "@tanstack/react-query";
import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { toast } from "sonner";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type * as ExternalLoginModule from "@/entities/external-login";
import { type ExternalLoginProvider } from "@/entities/external-login";
import { EnvelopeError } from "@/shared/api";
import { renderWithProviders } from "@/test/render";
import { externalLoginSchema } from "../model/schemas";
import { ConfigureExternalLoginButton } from "../ui/configure-external-login-button";
import { ToggleExternalLoginButton } from "../ui/toggle-external-login-button";

vi.mock("sonner", () => ({ toast: { success: vi.fn(), error: vi.fn() } }));

const save = vi.hoisted(() => vi.fn());
vi.mock("@/entities/external-login", async (original) => {
  const actual = await original<typeof ExternalLoginModule>();
  return { ...actual, externalLoginApi: { ...actual.externalLoginApi, save } };
});

const SECRET = "s3cr3t-value-12345678";

const fresh: ExternalLoginProvider = {
  alias: "yandex",
  configured: false,
  enabled: false,
  clientId: null,
  secretSet: false,
  secretHint: null,
  secretUpdatedAt: null,
  callbackUrl: "https://kc.example.com/realms/shop/broker/yandex/endpoint",
};

const configured: ExternalLoginProvider = {
  ...fresh,
  configured: true,
  enabled: true,
  clientId: "my-client",
  secretSet: true,
  secretHint: "5678",
};

const valid = (configuredAlready: boolean, values: { clientId?: string; clientSecret?: string }) =>
  externalLoginSchema(configuredAlready).safeParse({ clientId: "", clientSecret: "", ...values })
    .success;

describe("правила формы — как на сервере", () => {
  it("первое сохранение: нужны и Client ID, и секрет", () => {
    expect(valid(false, { clientId: "my-client", clientSecret: SECRET })).toBe(true);
    expect(valid(false, { clientId: "my-client" })).toBe(false);
    expect(valid(false, { clientSecret: SECRET })).toBe(false);
  });

  it("у настроенного пустые поля — «не менять»", () => {
    expect(valid(true, {})).toBe(true);
    expect(valid(true, { clientId: "other" })).toBe(true);
    expect(valid(true, { clientSecret: SECRET })).toBe(true);
  });

  it("Client ID: латиница, цифры, точка, дефис, подчёркивание, до 100", () => {
    expect(valid(true, { clientId: "a.b-c_1" })).toBe(true);
    expect(valid(true, { clientId: "with space" })).toBe(false);
    expect(valid(true, { clientId: "кириллица" })).toBe(false);
    expect(valid(true, { clientId: "a".repeat(100) })).toBe(true);
    expect(valid(true, { clientId: "a".repeat(101) })).toBe(false);
  });

  it("секрет: 16–200 печатных знаков без пробелов и без «${»", () => {
    expect(valid(true, { clientSecret: "1234567890123456" })).toBe(true);
    expect(valid(true, { clientSecret: "123456789012345" })).toBe(false);
    expect(valid(true, { clientSecret: "a".repeat(200) })).toBe(true);
    expect(valid(true, { clientSecret: "a".repeat(201) })).toBe(false);
    expect(valid(true, { clientSecret: "has space inside!!" })).toBe(false);
    expect(valid(true, { clientSecret: "trailing-space-1234 " })).toBe(false);
    expect(valid(true, { clientSecret: "${vault.key}1234567890" })).toBe(false);
    expect(valid(true, { clientSecret: "pa$$word12345678" })).toBe(true);
  });
});

describe("ConfigureExternalLoginButton", () => {
  beforeEach(() => {
    vi.mocked(toast.error).mockClear();
    save.mockReset().mockImplementation(() => Promise.resolve(configured));
  });

  it("поле секрета — password без автозаполнения; первое сохранение отправляет Client ID и секрет", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ConfigureExternalLoginButton provider={fresh} />);

    await user.click(screen.getByRole("button", { name: "Настроить" }));
    const secret = screen.getByLabelText("Секрет");
    expect(secret).toHaveAttribute("type", "password");
    expect(secret).toHaveAttribute("autocomplete", "new-password");
    await user.type(screen.getByLabelText("Client ID"), " my-client ");
    await user.type(secret, SECRET);
    await user.click(screen.getByRole("button", { name: "Сохранить" }));

    expect(save).toHaveBeenCalledWith("yandex", { clientId: "my-client", clientSecret: SECRET });
  });

  it("первое сохранение без секрета не уходит на сервер", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ConfigureExternalLoginButton provider={fresh} />);

    await user.click(screen.getByRole("button", { name: "Настроить" }));
    await user.type(screen.getByLabelText("Client ID"), "my-client");
    await user.click(screen.getByRole("button", { name: "Сохранить" }));

    expect(await screen.findByText("Нужен секрет")).toBeInTheDocument();
    expect(save).not.toHaveBeenCalled();
  });

  it("у настроенного: секрета в окне нет, пустое поле не отправляется, Client ID уже вписан", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ConfigureExternalLoginButton provider={configured} />);

    await user.click(screen.getByRole("button", { name: "Изменить" }));
    expect(screen.getByLabelText("Client ID")).toHaveValue("my-client");
    expect(screen.getByLabelText("Секрет")).toHaveValue("");
    expect(screen.getByLabelText("Секрет")).toHaveAttribute(
      "placeholder",
      "оставьте пустым, чтобы не менять",
    );
    await user.clear(screen.getByLabelText("Client ID"));
    await user.type(screen.getByLabelText("Client ID"), "other-client");
    await user.click(screen.getByRole("button", { name: "Сохранить" }));

    expect(save).toHaveBeenCalledWith("yandex", {
      clientId: "other-client",
      clientSecret: undefined,
    });
  });

  it("после сохранения секрета нет ни в кэше мутаций, ни в кэше запросов", async () => {
    const queryClient = new QueryClient();
    const user = userEvent.setup();
    renderWithProviders(<ConfigureExternalLoginButton provider={fresh} />, queryClient);

    await user.click(screen.getByRole("button", { name: "Настроить" }));
    await user.type(screen.getByLabelText("Client ID"), "my-client");
    await user.type(screen.getByLabelText("Секрет"), SECRET);
    await user.click(screen.getByRole("button", { name: "Сохранить" }));

    await waitFor(() => expect(save).toHaveBeenCalled());
    await waitFor(() => expect(queryClient.getMutationCache().getAll()).toHaveLength(0));
    expect(
      JSON.stringify(
        queryClient
          .getQueryCache()
          .getAll()
          .map((query) => query.state.data),
      ),
    ).not.toContain(SECRET);
  });

  it("не удалось сохранить: окно остаётся, Client ID на месте, секрета нет в тексте ошибки", async () => {
    save.mockRejectedValue(
      new EnvelopeError(
        {
          type: "VALIDATION",
          messages: [
            { code: "externalLogin.invalid", message: "Сервер входа не принял значение." },
          ],
        },
        400,
      ),
    );
    const user = userEvent.setup();
    renderWithProviders(<ConfigureExternalLoginButton provider={fresh} />);

    await user.click(screen.getByRole("button", { name: "Настроить" }));
    await user.type(screen.getByLabelText("Client ID"), "my-client");
    await user.type(screen.getByLabelText("Секрет"), SECRET);
    await user.click(screen.getByRole("button", { name: "Сохранить" }));

    await waitFor(() => expect(toast.error).toHaveBeenCalled());
    expect(screen.getByLabelText("Client ID")).toHaveValue("my-client");
    expect(JSON.stringify(vi.mocked(toast.error).mock.calls)).not.toContain(SECRET);
    expect(document.body.textContent).not.toContain(SECRET);
  });

  it("при повторном открытии — актуальные данные провайдера, а не введённое раньше", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ConfigureExternalLoginButton provider={configured} />);

    await user.click(screen.getByRole("button", { name: "Изменить" }));
    await user.clear(screen.getByLabelText("Client ID"));
    await user.type(screen.getByLabelText("Client ID"), "typed-and-cancelled");
    await user.click(screen.getByRole("button", { name: "Отмена" }));
    await user.click(screen.getByRole("button", { name: "Изменить" }));

    expect(screen.getByLabelText("Client ID")).toHaveValue("my-client");
  });

  it("после закрытия окна введённый секрет не остаётся в поле", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ConfigureExternalLoginButton provider={configured} />);

    await user.click(screen.getByRole("button", { name: "Изменить" }));
    await user.type(screen.getByLabelText("Секрет"), SECRET);
    await user.click(screen.getByRole("button", { name: "Отмена" }));
    await user.click(screen.getByRole("button", { name: "Изменить" }));

    expect(screen.getByLabelText("Секрет")).toHaveValue("");
  });
});

describe("ToggleExternalLoginButton", () => {
  beforeEach(() => {
    vi.mocked(toast.error).mockClear();
    save.mockReset().mockImplementation(() => Promise.resolve(configured));
  });

  it("ненастроенный провайдер не включить", () => {
    renderWithProviders(<ToggleExternalLoginButton provider={fresh} />);

    expect(screen.getByRole("button", { name: "Включить" })).toBeDisabled();
  });

  it("настроенный выключенный — включается сразу", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ToggleExternalLoginButton provider={{ ...configured, enabled: false }} />);

    await user.click(screen.getByRole("button", { name: "Включить" }));

    expect(save).toHaveBeenCalledWith("yandex", { enabled: true });
  });

  it("включённый — выключается только после подтверждения в окне «Выключить …?»", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ToggleExternalLoginButton provider={configured} />);

    await user.click(screen.getByRole("button", { name: "Выключить" }));
    expect(save).not.toHaveBeenCalled();
    expect(screen.getByText("Выключить вход через Яндекс ID?")).toBeInTheDocument();
    await user.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Выключить" }));

    expect(save).toHaveBeenCalledWith("yandex", { enabled: false });
  });

  it("пока запрос идёт, кнопки недоступны", async () => {
    let finish: (value: ExternalLoginProvider) => void = () => undefined;
    save.mockReturnValue(new Promise<ExternalLoginProvider>((resolve) => (finish = resolve)));
    const user = userEvent.setup();
    renderWithProviders(<ToggleExternalLoginButton provider={{ ...configured, enabled: false }} />);

    await user.click(screen.getByRole("button", { name: "Включить" }));

    await waitFor(() => expect(screen.getByRole("button", { name: "Включить" })).toBeDisabled());
    finish(configured);
  });
});
