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
      "Нет",
      "Свежий вход",
      "Второй фактор",
    ]);
    expect(options.every((option) => !(option as HTMLOptionElement).disabled)).toBe(true);
    expect(screen.getByLabelText("Подтверждение")).toHaveValue("none");
  });

  it("приложение объявило «свежий вход» — ниже опустить нельзя, пояснение про «только усилить»", () => {
    renderWithProviders(
      <StepUpSelect
        clientId="orders"
        permission={permission({ stepUp: "recent", stepUpDeclared: "recent" })}
      />,
    );

    expect(screen.getByRole("option", { name: "Нет" })).toBeDisabled();
    expect(screen.getByRole("option", { name: "Свежий вход" })).toBeEnabled();
    expect(screen.getByRole("option", { name: "Второй фактор" })).toBeEnabled();
    expect(screen.getByText(/Приложение требует не ниже «свежий вход»/)).toBeInTheDocument();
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
