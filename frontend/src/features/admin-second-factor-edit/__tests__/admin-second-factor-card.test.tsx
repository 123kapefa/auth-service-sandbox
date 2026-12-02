import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type * as SettingsModule from "@/entities/sign-in-settings";
import { renderWithProviders } from "@/test/render";
import { AdminSecondFactorCard } from "../ui/admin-second-factor-card";

const saveSecondFactor = vi.hoisted(() => vi.fn());
vi.mock("@/entities/sign-in-settings", async (original) => {
  const actual = await original<typeof SettingsModule>();
  return { ...actual, signInSettingsApi: { ...actual.signInSettingsApi, saveSecondFactor } };
});

describe("AdminSecondFactorCard", () => {
  beforeEach(() =>
    saveSecondFactor
      .mockReset()
      .mockImplementation((settings: object) => Promise.resolve(settings)),
  );

  it("выключено — «выключено» и «Включить»; объяснение: кому нужен фактор и что не затронуто", () => {
    renderWithProviders(<AdminSecondFactorCard settings={{ enabled: false }} />);

    expect(screen.getByText("выключено")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Включить" })).toBeInTheDocument();
    expect(screen.getByText(/Покупатели и ключи сервисов не затронуты/)).toBeInTheDocument();
    expect(screen.getByText(/Код на телефон или почту фактором не считается/)).toBeInTheDocument();
  });

  it("включение — сначала предупреждение, сохраняется после подтверждения", async () => {
    const user = userEvent.setup();
    renderWithProviders(<AdminSecondFactorCard settings={{ enabled: false }} />);

    await user.click(screen.getByRole("button", { name: "Включить" }));

    const dialog = await screen.findByRole("dialog");
    expect(
      within(dialog).getByText(
        /Админы без второго фактора при следующем входе будут вынуждены настроить его/,
      ),
    ).toBeInTheDocument();
    expect(saveSecondFactor).not.toHaveBeenCalled();

    await user.click(within(dialog).getByRole("button", { name: "Включить" }));
    expect(saveSecondFactor).toHaveBeenCalledWith({ enabled: true });
  });

  it("отмена в предупреждении — ничего не уходит", async () => {
    const user = userEvent.setup();
    renderWithProviders(<AdminSecondFactorCard settings={{ enabled: false }} />);

    await user.click(screen.getByRole("button", { name: "Включить" }));
    await user.click(
      within(await screen.findByRole("dialog")).getByRole("button", { name: "Отмена" }),
    );

    expect(saveSecondFactor).not.toHaveBeenCalled();
  });

  it("выключение — сразу, без вопроса", async () => {
    const user = userEvent.setup();
    renderWithProviders(<AdminSecondFactorCard settings={{ enabled: true }} />);

    expect(screen.getByText("включено")).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Выключить" }));

    expect(saveSecondFactor).toHaveBeenCalledWith({ enabled: false });
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
  });
});
