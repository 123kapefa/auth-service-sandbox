import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type * as UserModule from "@/entities/user";
import { renderWithProviders } from "@/test/render";
import { UnlinkExternalLogin } from "../ui/unlink-external-login";

const toast = vi.hoisted(() => ({ success: vi.fn(), error: vi.fn(), warning: vi.fn() }));
vi.mock("sonner", () => ({ toast }));

const unlinkExternalLogin = vi.hoisted(() => vi.fn());
vi.mock("@/entities/user", async (original) => {
  const actual = await original<typeof UserModule>();
  return { ...actual, userApi: { ...actual.userApi, unlinkExternalLogin } };
});

describe("UnlinkExternalLogin", () => {
  const outcome = (notice: string, sessionsEnded: boolean) => ({
    methods: { methods: [], linkedProviders: [] },
    notice,
    sessionsEnded,
  });

  beforeEach(() => {
    toast.success.mockReset();
    toast.warning.mockReset();
    unlinkExternalLogin.mockReset().mockResolvedValue(outcome("email", true));
  });

  async function confirmUnlink() {
    const actor = userEvent.setup();
    renderWithProviders(
      <UnlinkExternalLogin userId="u1" provider="yandex" title="Яндекс ID" blocked={null} />,
    );
    await actor.click(screen.getByRole("button", { name: "Отвязать Яндекс ID" }));
    const dialog = await screen.findByRole("dialog", { name: "Отвязать Яндекс ID?" });
    await actor.click(within(dialog).getByRole("button", { name: "Отвязать" }));
  }

  it("всё прошло — «Внешний вход отвязан» без предупреждений", async () => {
    await confirmUnlink();

    await waitFor(() => expect(toast.success).toHaveBeenCalledWith("Внешний вход отвязан"));
    expect(toast.warning).not.toHaveBeenCalled();
  });

  it("человеку не сообщили — предупреждение", async () => {
    unlinkExternalLogin.mockResolvedValue(outcome("no_email", true));
    await confirmUnlink();

    await waitFor(() =>
      expect(toast.warning).toHaveBeenCalledWith(
        "Внешний вход отвязан",
        expect.objectContaining({
          description: expect.stringContaining("Человеку не сообщили") as string,
        }),
      ),
    );
  });

  it("сессии не завершились — успех с предупреждением про «Выйти везде»", async () => {
    unlinkExternalLogin.mockResolvedValue(outcome("email", false));
    await confirmUnlink();

    await waitFor(() =>
      expect(toast.warning).toHaveBeenCalledWith(
        "Внешний вход отвязан",
        expect.objectContaining({
          description: expect.stringContaining("Выйти везде") as string,
        }),
      ),
    );
  });

  it("после подтверждения — запрос отвязки провайдера", async () => {
    const actor = userEvent.setup();
    renderWithProviders(
      <UnlinkExternalLogin userId="u1" provider="yandex" title="Яндекс ID" blocked={null} />,
    );

    await actor.click(screen.getByRole("button", { name: "Отвязать Яндекс ID" }));
    const dialog = await screen.findByRole("dialog", { name: "Отвязать Яндекс ID?" });
    await actor.click(within(dialog).getByRole("button", { name: "Отвязать" }));

    expect(unlinkExternalLogin).toHaveBeenCalledWith("u1", "yandex");
  });

  it("последний способ — кнопка неактивна с причиной", () => {
    renderWithProviders(
      <UnlinkExternalLogin
        userId="u1"
        provider="esia"
        title="Госуслуги"
        blocked="Последний способ входа — отвязать нельзя."
      />,
    );

    expect(screen.getByRole("button", { name: "Отвязать Госуслуги" })).toBeDisabled();
    expect(screen.getByText("Последний способ входа — отвязать нельзя.")).toBeInTheDocument();
  });
});
