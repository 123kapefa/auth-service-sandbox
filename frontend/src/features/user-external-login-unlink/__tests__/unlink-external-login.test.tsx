import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type * as UserModule from "@/entities/user";
import { renderWithProviders } from "@/test/render";
import { UnlinkExternalLogin } from "../ui/unlink-external-login";

const unlinkExternalLogin = vi.hoisted(() => vi.fn());
vi.mock("@/entities/user", async (original) => {
  const actual = await original<typeof UserModule>();
  return { ...actual, userApi: { ...actual.userApi, unlinkExternalLogin } };
});

describe("UnlinkExternalLogin", () => {
  beforeEach(() =>
    unlinkExternalLogin.mockReset().mockResolvedValue({ methods: [], linkedProviders: [] }),
  );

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
