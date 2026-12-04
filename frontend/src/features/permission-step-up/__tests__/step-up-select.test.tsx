import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { toast } from "sonner";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type * as CatalogModule from "@/entities/app-catalog";
import { type AppPermission } from "@/entities/app-catalog";
import { EnvelopeError } from "@/shared/api";
import { renderWithProviders } from "@/test/render";
import { StepUpSelect } from "../ui/step-up-select";

vi.mock("sonner", () => ({ toast: { success: vi.fn(), error: vi.fn() } }));

const setPermissionStepUp = vi.hoisted(() => vi.fn());
vi.mock("@/entities/app-catalog", async (original) => {
  const actual = await original<typeof CatalogModule>();
  return { ...actual, appCatalogApi: { ...actual.appCatalogApi, setPermissionStepUp } };
});

const permission = (overrides: Partial<AppPermission> = {}): AppPermission => ({
  name: "orders.cancel",
  description: "Отмена заказа",
  source: "code",
  stepUp: "none",
  stepUpDeclared: "none",
  stepUpAdmin: "none",
  ...overrides,
});

describe("StepUpSelect", () => {
  beforeEach(() => {
    vi.mocked(toast.error).mockClear();
    setPermissionStepUp.mockReset().mockResolvedValue([]);
  });

  it("предлагает три уровня; ничего не объявлено — выбрать можно любой", () => {
    renderWithProviders(<StepUpSelect clientId="orders" permission={permission()} />);

    const options = screen.getAllByRole("option");
    expect(options.map((option) => option.textContent)).toEqual([
      "Не усиливать",
      "Свежий вход",
      "Второй фактор",
    ]);
    expect(options.every((option) => !(option as HTMLOptionElement).disabled)).toBe(true);
    expect(screen.getByLabelText("Подтверждение")).toHaveValue("none");
  });

  it("приложение объявило «второй фактор» — «Свежий вход» ниже объявленного недоступен, «Не усиливать» снимает только усиление", () => {
    renderWithProviders(
      <StepUpSelect
        clientId="orders"
        permission={permission({ stepUp: "second-factor", stepUpDeclared: "second-factor" })}
      />,
    );

    expect(screen.getByRole("option", { name: "Свежий вход" })).toBeDisabled();
    expect(screen.getByRole("option", { name: "Второй фактор" })).toBeEnabled();
    expect(screen.getByRole("option", { name: "Не усиливать" })).toBeEnabled();
  });

  it("задано приложением и усилено админом — раздельно; список показывает усиление админа, а не итог", () => {
    renderWithProviders(
      <StepUpSelect
        clientId="orders"
        permission={permission({
          stepUp: "second-factor",
          stepUpDeclared: "recent",
          stepUpAdmin: "second-factor",
        })}
      />,
    );

    expect(screen.getByLabelText("Подтверждение")).toHaveValue("second-factor");
    expect(screen.getByText("Задано приложением: свежий вход")).toBeInTheDocument();
    expect(
      screen.getByText(/Усилено админом: второй фактор · итог: второй фактор/),
    ).toBeInTheDocument();
  });

  it("приложение ничего не требует, админ зафиксировал «свежий вход» — виден как усиление админа", () => {
    renderWithProviders(
      <StepUpSelect
        clientId="orders"
        permission={permission({ stepUp: "recent", stepUpDeclared: "none", stepUpAdmin: "recent" })}
      />,
    );

    expect(screen.getByText("Задано приложением: ничего")).toBeInTheDocument();
    expect(screen.getByText(/Усилено админом: свежий вход/)).toBeInTheDocument();
  });

  it("«Не усиливать» отправляет none", async () => {
    const user = userEvent.setup();
    renderWithProviders(
      <StepUpSelect
        clientId="orders"
        permission={permission({
          stepUp: "recent",
          stepUpDeclared: "recent",
          stepUpAdmin: "recent",
        })}
      />,
    );

    await user.selectOptions(screen.getByLabelText("Подтверждение"), "none");

    await waitFor(() =>
      expect(setPermissionStepUp).toHaveBeenCalledWith("orders", "orders.cancel", "none"),
    );
  });

  it("вход админа устарел — уведомление «Войти заново» с текстом ошибки", async () => {
    setPermissionStepUp.mockRejectedValue(
      new EnvelopeError(
        {
          type: "AUTHORIZATION",
          messages: [{ code: "auth.reauthentication_required", message: "Войдите заново" }],
        },
        403,
      ),
    );
    const user = userEvent.setup();
    renderWithProviders(<StepUpSelect clientId="orders" permission={permission()} />);

    await user.selectOptions(screen.getByLabelText("Подтверждение"), "recent");

    await waitFor(() => expect(toast.error).toHaveBeenCalled());
    expect(JSON.stringify(vi.mocked(toast.error).mock.calls)).toContain("Войти заново");
  });

  it("выбор уровня отправляет его в сервис", async () => {
    const user = userEvent.setup();
    renderWithProviders(<StepUpSelect clientId="orders" permission={permission()} />);

    await user.selectOptions(screen.getByLabelText("Подтверждение"), "second-factor");

    await waitFor(() =>
      expect(setPermissionStepUp).toHaveBeenCalledWith("orders", "orders.cancel", "second-factor"),
    );
    expect(toast.success).toHaveBeenCalledWith("Подтверждение для orders.cancel: второй фактор");
  });

  it("ошибка сервиса — уведомление с её текстом", async () => {
    setPermissionStepUp.mockRejectedValue(
      new EnvelopeError(
        {
          type: "CONFLICT",
          messages: [{ code: "apps.step_up_below_declared", message: "Ниже опустить нельзя" }],
        },
        409,
      ),
    );
    const user = userEvent.setup();
    renderWithProviders(<StepUpSelect clientId="orders" permission={permission()} />);

    await user.selectOptions(screen.getByLabelText("Подтверждение"), "recent");

    await waitFor(() => expect(toast.error).toHaveBeenCalled());
  });
});
