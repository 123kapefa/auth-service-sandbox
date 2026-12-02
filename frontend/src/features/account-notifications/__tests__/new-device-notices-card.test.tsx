import { QueryClient } from "@tanstack/react-query";
import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { toast } from "sonner";
import { afterEach, describe, expect, it, vi } from "vitest";
import {
  accountNotificationsQueries,
  type NotificationSettings,
} from "@/entities/account-notifications";
import { apiClient, EnvelopeError } from "@/shared/api";
import { renderWithProviders } from "@/test/render";
import { NewDeviceNoticesCard } from "../ui/new-device-notices-card";

vi.mock("sonner", () => ({ toast: { success: vi.fn(), error: vi.fn() } }));

function renderCard(settings: NotificationSettings) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  queryClient.setQueryData(accountNotificationsQueries.settings().queryKey, settings);
  return renderWithProviders(<NewDeviceNoticesCard />, queryClient);
}

const toggle = () => screen.getByRole("checkbox", { name: /Сообщать о входе с нового устройства/ });

describe("NewDeviceNoticesCard", () => {
  afterEach(() => vi.restoreAllMocks());

  it("включено по умолчанию — галочка стоит", () => {
    renderCard({ newDevice: true, newDeviceAvailable: true });

    expect(toggle()).toBeChecked();
  });

  it("проект выключил уведомления — карточки нет", () => {
    renderCard({ newDevice: true, newDeviceAvailable: false });

    expect(screen.queryByRole("region", { name: "Уведомления" })).toBeNull();
    expect(screen.queryByRole("checkbox")).toBeNull();
  });

  it("снять галочку — PUT {newDevice: false}, галочка снята, уведомление об успехе", async () => {
    const put = vi
      .spyOn(apiClient, "put")
      .mockResolvedValue({ data: { result: { newDevice: false, newDeviceAvailable: true } } });
    renderCard({ newDevice: true, newDeviceAvailable: true });

    await userEvent.click(toggle());

    expect(put).toHaveBeenCalledWith("/me/notifications", { newDevice: false });
    await waitFor(() => expect(toggle()).not.toBeChecked());
    expect(toast.success).toHaveBeenCalledWith("Уведомления о новых устройствах выключены");
  });

  it("поставить галочку обратно — PUT {newDevice: true}", async () => {
    const put = vi
      .spyOn(apiClient, "put")
      .mockResolvedValue({ data: { result: { newDevice: true, newDeviceAvailable: true } } });
    renderCard({ newDevice: false, newDeviceAvailable: true });

    await userEvent.click(toggle());

    expect(put).toHaveBeenCalledWith("/me/notifications", { newDevice: true });
    await waitFor(() => expect(toggle()).toBeChecked());
    expect(toast.success).toHaveBeenCalledWith("Уведомления о новых устройствах включены");
  });

  it("нужен недавний вход — ошибка с «Войти заново», галочка остаётся", async () => {
    vi.spyOn(apiClient, "put").mockRejectedValue(
      new EnvelopeError(
        {
          type: "AUTHORIZATION",
          messages: [
            { code: "auth.reauthentication_required", message: "Подтвердите, что это вы." },
          ],
        },
        403,
      ),
    );
    renderCard({ newDevice: true, newDeviceAvailable: true });

    await userEvent.click(toggle());

    await waitFor(() => expect(toast.error).toHaveBeenCalled());
    expect(vi.mocked(toast.error).mock.calls[0]?.[1]).toMatchObject({
      action: { label: "Войти заново" },
    });
    expect(toggle()).toBeChecked();
  });
});
