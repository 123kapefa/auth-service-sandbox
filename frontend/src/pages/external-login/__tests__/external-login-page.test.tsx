import { QueryClient } from "@tanstack/react-query";
import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { externalLoginQueries, type ExternalLoginProvider } from "@/entities/external-login";
import { renderWithProviders } from "@/test/render";
import { ExternalLoginPage } from "../ui/external-login-page";

const CALLBACK = "https://kc.example.com/realms/shop/broker/yandex/endpoint";

const provider = (overrides: Partial<ExternalLoginProvider> = {}): ExternalLoginProvider => ({
  alias: "yandex",
  configured: false,
  enabled: false,
  clientId: null,
  secretSet: false,
  secretHint: null,
  secretUpdatedAt: null,
  callbackUrl: CALLBACK,
  ...overrides,
});

function render(providers: ExternalLoginProvider[]) {
  const queryClient = new QueryClient();
  queryClient.setQueryData(externalLoginQueries.list().queryKey, providers);
  renderWithProviders(<ExternalLoginPage />, queryClient);
}

describe("ExternalLoginPage", () => {
  it("не настроен: метка, «Настроить», «Включить» недоступно, адрес возврата для кабинета Яндекса", () => {
    render([provider()]);

    const item = screen.getByText("Яндекс ID").closest("li") as HTMLElement;
    expect(within(item).getByText("не настроен")).toBeInTheDocument();
    expect(within(item).getByRole("button", { name: "Настроить" })).toBeInTheDocument();
    expect(within(item).getByRole("button", { name: "Включить" })).toBeDisabled();
    expect(within(item).getByText(CALLBACK)).toBeInTheDocument();
    expect(within(item).getByRole("button", { name: "Скопировать" })).toBeInTheDocument();
  });

  it("настроен и включён: Client ID, «задан · …5678 · изменён …», секрета на экране нет", () => {
    render([
      provider({
        configured: true,
        enabled: true,
        clientId: "my-client",
        secretSet: true,
        secretHint: "5678",
        secretUpdatedAt: "2026-12-09T10:00:00Z",
      }),
    ]);

    const item = screen.getByText("Яндекс ID").closest("li") as HTMLElement;
    expect(within(item).getByText("включён")).toBeInTheDocument();
    expect(within(item).getByText("my-client")).toBeInTheDocument();
    expect(within(item).getByText(/задан · …5678 · изменён/)).toBeInTheDocument();
    expect(within(item).getByRole("button", { name: "Изменить" })).toBeInTheDocument();
    expect(within(item).getByRole("button", { name: "Выключить" })).toBeInTheDocument();
  });

  it("секрет сменили вне админки: просто «задан», без подсказки", () => {
    render([provider({ configured: true, clientId: "c", secretSet: true })]);

    expect(screen.getByText("задан")).toBeInTheDocument();
    expect(screen.getByText("выключен")).toBeInTheDocument();
  });

  it("«Скопировать» кладёт адрес возврата в буфер и подтверждает", async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    const user = userEvent.setup();
    render([provider()]);
    Object.defineProperty(navigator, "clipboard", { value: { writeText }, configurable: true });

    await user.click(screen.getByRole("button", { name: "Скопировать" }));

    expect(writeText).toHaveBeenCalledWith(CALLBACK);
    await waitFor(() =>
      expect(screen.getByRole("button", { name: "Скопировано" })).toBeInTheDocument(),
    );
  });

  it("Госуслуги: поля, токен только «задан», проверка, адрес возврата и справка «Как подключить»", () => {
    render([
      provider(),
      provider({
        alias: "esia",
        configured: true,
        clientId: "MYSYS",
        signerUrl: "https://signer.example.com/sign",
        certificateHash: "AB".repeat(32),
        environment: "test",
        signerTokenSet: true,
        checkedAt: "2026-12-10T10:00:00Z",
        callbackUrl: "https://kc.example.com/realms/shop/broker/esia/endpoint",
      }),
    ]);

    const item = screen.getByText("Госуслуги").closest("li") as HTMLElement;
    expect(within(item).getByText("MYSYS")).toBeInTheDocument();
    expect(within(item).getByText("тестовая")).toBeInTheDocument();
    expect(within(item).getByText("https://signer.example.com/sign")).toBeInTheDocument();
    expect(within(item).getByText("задан")).toBeInTheDocument();
    expect(within(item).getByText(/пройдена/)).toBeInTheDocument();
    expect(
      within(item).getByText("https://kc.example.com/realms/shop/broker/esia/endpoint"),
    ).toBeInTheDocument();
    expect(within(item).getByRole("button", { name: "Проверить подключение" })).toBeEnabled();
    expect(within(item).getByRole("button", { name: "Включить" })).toBeInTheDocument();
    expect(within(item).getByText("Как подключить Госуслуги")).toBeInTheDocument();
  });

  it("Госуслуги включены, но настройки менялись после проверки — «проверьте заново»", () => {
    render([
      provider(),
      provider({
        alias: "esia",
        configured: true,
        enabled: true,
        clientId: "MYSYS",
        signerUrl: "https://s.example.com/sign",
        certificateHash: "AB".repeat(32),
        environment: "prod",
        checkedAt: null,
      }),
    ]);

    const item = screen.getByText("Госуслуги").closest("li") as HTMLElement;
    expect(within(item).getByText("проверьте заново")).toBeInTheDocument();
    expect(within(item).getByRole("button", { name: "Выключить" })).toBeInTheDocument();
  });

  it("Госуслуги не настроены: «Настроить», проверять и включать нельзя", () => {
    render([provider({ alias: "esia", signerTokenSet: false, callbackUrl: "https://kc/esia" })]);

    const item = screen.getByText("Госуслуги").closest("li") as HTMLElement;
    expect(within(item).getByText("не настроен")).toBeInTheDocument();
    expect(within(item).getByRole("button", { name: "Настроить" })).toBeInTheDocument();
    expect(within(item).getByRole("button", { name: "Проверить подключение" })).toBeDisabled();
    expect(within(item).getByRole("button", { name: "Включить без проверки" })).toBeDisabled();
  });

  it("провайдеров нет — подсказка", () => {
    render([]);

    expect(screen.getByText("Провайдеров пока нет")).toBeInTheDocument();
  });
});
