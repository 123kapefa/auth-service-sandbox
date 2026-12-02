import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type * as SettingsModule from "@/entities/pwned-password-settings";
import { type PwnedPasswordSettings } from "@/entities/pwned-password-settings";
import { renderWithProviders } from "@/test/render";
import { PwnedPasswordCard } from "../ui/pwned-password-card";

const save = vi.hoisted(() => vi.fn());
vi.mock("@/entities/pwned-password-settings", async (original) => {
  const actual = await original<typeof SettingsModule>();
  return { ...actual, pwnedPasswordSettingsApi: { ...actual.pwnedPasswordSettingsApi, save } };
});

const SETTINGS: PwnedPasswordSettings = { enabled: true, available: true };

describe("PwnedPasswordCard", () => {
  beforeEach(() =>
    save
      .mockReset()
      .mockImplementation((enabled: boolean) => Promise.resolve({ ...SETTINGS, enabled })),
  );

  it("показывает подпись и состояние: по умолчанию включено", () => {
    renderWithProviders(<PwnedPasswordCard settings={SETTINGS} />);

    expect(
      screen.getByText(
        "Проверять пароли по базам утечек (отправляется только короткая часть хеша)",
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByRole("checkbox", { name: "Проверять пароли по базам утечек" }),
    ).toBeChecked();
    expect(screen.getByText("включено")).toBeInTheDocument();
    expect(screen.queryByRole("note")).not.toBeInTheDocument();
  });

  it("снятая галочка сразу уходит на сервер", async () => {
    const user = userEvent.setup();
    renderWithProviders(<PwnedPasswordCard settings={SETTINGS} />);

    await user.click(screen.getByRole("checkbox", { name: "Проверять пароли по базам утечек" }));

    expect(save).toHaveBeenCalledWith(false);
  });

  it("выключено — включить можно", async () => {
    const user = userEvent.setup();
    renderWithProviders(<PwnedPasswordCard settings={{ enabled: false, available: true }} />);

    expect(screen.getByText("выключено")).toBeInTheDocument();
    await user.click(screen.getByRole("checkbox", { name: "Проверять пароли по базам утечек" }));

    expect(save).toHaveBeenCalledWith(true);
  });

  it("сервис проверки отключён в Keycloak — предупреждение", () => {
    renderWithProviders(<PwnedPasswordCard settings={{ enabled: true, available: false }} />);

    expect(screen.getByRole("note")).toHaveTextContent("пароли не проверяются");
  });
});
