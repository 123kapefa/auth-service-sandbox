import { QueryClient } from "@tanstack/react-query";
import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { Suspense } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import {
  type AccountDeletion,
  accountDeletionApi,
  accountDeletionQueries,
} from "@/entities/account-deletion";
import { renderWithProviders } from "@/test/render";
import { AccountDeletionPage } from "../ui/account-deletion-page";

vi.mock("sonner", () => ({ toast: { success: vi.fn(), error: vi.fn() } }));

const none: AccountDeletion = {
  status: "none",
  requestedAt: null,
  scheduledAt: null,
  graceDays: 14,
  blockedApps: [],
};

const pending: AccountDeletion = {
  status: "pending",
  requestedAt: "2026-12-01T10:00:00Z",
  scheduledAt: "2026-12-15T10:00:00Z",
  graceDays: 14,
  blockedApps: [],
};

function renderPage(state: AccountDeletion) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  queryClient.setQueryData(accountDeletionQueries.state().queryKey, state);
  return renderWithProviders(
    <Suspense>
      <AccountDeletionPage />
    </Suspense>,
    queryClient,
  );
}

describe("AccountDeletionPage", () => {
  beforeEach(() => vi.restoreAllMocks());

  it("объясняет, что будет удалено, и срок ожидания", () => {
    renderPage(none);

    expect(screen.getByRole("heading", { name: "Удаление аккаунта" })).toBeInTheDocument();
    const info = screen.getByRole("region", { name: "Что будет удалено" });
    expect(info).toHaveTextContent("через 14 дн.");
    expect(info).toHaveTextContent("Сервисы проекта");
    expect(info).toHaveTextContent("отменить в любой момент");
    expect(screen.queryByRole("region", { name: "Удаление запланировано" })).toBeNull();
  });

  it("запрос уходит только после ввода слова УДАЛИТЬ", async () => {
    const user = userEvent.setup();
    const request = vi.spyOn(accountDeletionApi, "request").mockResolvedValue(pending);
    renderPage(none);

    await user.click(screen.getByRole("button", { name: "Удалить аккаунт" }));
    // Окно открыто — страница под ним скрыта от дерева доступности, остаётся только кнопка окна.
    const submit = screen.getByRole("button", { name: "Удалить аккаунт" });
    expect(submit).toBeDisabled();

    await user.type(screen.getByLabelText(/введите слово/i), "удалить");
    expect(submit).toBeEnabled();
    await user.click(submit);

    await waitFor(() => expect(request).toHaveBeenCalledTimes(1));
    // После запроса страница показывает «запланировано» и кнопку отмены.
    expect(await screen.findByRole("region", { name: "Удаление запланировано" })).toHaveTextContent(
      "будет удалён",
    );
    expect(screen.getByRole("button", { name: "Отменить удаление" })).toBeInTheDocument();
  });

  it("запланировано: дата и отмена; отмена возвращает состояние «нет запроса»", async () => {
    const user = userEvent.setup();
    const cancel = vi.spyOn(accountDeletionApi, "cancel").mockResolvedValue(none);
    renderPage(pending);

    expect(screen.getByRole("region", { name: "Удаление запланировано" })).toHaveTextContent(
      "работает как обычно",
    );
    expect(screen.getByRole("button", { name: "Отменить удаление" })).toBeInTheDocument();
    // Пока ждём, второй запрос не предлагается.
    expect(screen.queryByRole("button", { name: "Удалить аккаунт" })).toBeNull();

    await user.click(screen.getByRole("button", { name: "Отменить удаление" }));

    await waitFor(() => expect(cancel).toHaveBeenCalledTimes(1));
    expect(await screen.findByRole("button", { name: "Удалить аккаунт" })).toBeInTheDocument();
    expect(screen.queryByRole("region", { name: "Удаление запланировано" })).toBeNull();
  });

  it("остановлено: называет приложения, где человек последний админ, и позволяет запросить снова", () => {
    renderPage({
      ...none,
      status: "blocked",
      requestedAt: pending.requestedAt,
      scheduledAt: pending.scheduledAt,
      blockedApps: ["Менеджер 1С", "Склад"],
    });

    const blocked = screen.getByRole("region", { name: "Удаление остановлено" });
    expect(blocked).toHaveTextContent("единственный администратор приложений");
    expect(blocked).toHaveTextContent("Менеджер 1С, Склад");
    expect(blocked).toHaveTextContent("Передайте права");
    expect(screen.getByRole("button", { name: "Удалить аккаунт" })).toBeInTheDocument();
  });
});
