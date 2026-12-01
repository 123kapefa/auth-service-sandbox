import { QueryClient } from "@tanstack/react-query";
import { screen, within } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { subscriptionQueries } from "@/entities/event-subscription";
import { renderWithProviders } from "@/test/render";
import { SubscriptionsPage } from "../ui/subscriptions-page";

describe("SubscriptionsPage", () => {
  it("подписки: адрес, события, итог доставки и последний сбой; ключа в списке нет", () => {
    const queryClient = new QueryClient();
    queryClient.setQueryData(subscriptionQueries.list().queryKey, [
      {
        id: "1",
        name: "Профили",
        url: "https://profiles.example.com/events",
        eventTypes: ["user.blocked", "user.deleted"],
        app: "sandbox-bff",
        enabled: true,
        secretVersion: 2,
        createdAt: "2026-12-01T09:00:00Z",
        lastSuccessAt: "2026-12-01T10:00:00Z",
        lastFailureAt: "2026-12-01T11:00:00Z",
        lastError: "Получатель ответил HTTP 503.",
      },
      {
        id: "2",
        name: "Заказы",
        url: "https://orders.example.com/events",
        eventTypes: [],
        app: null,
        enabled: false,
        secretVersion: 1,
        createdAt: "2026-12-01T09:00:00Z",
        lastSuccessAt: null,
        lastFailureAt: null,
        lastError: null,
      },
    ]);

    renderWithProviders(<SubscriptionsPage />, queryClient);

    const profiles = screen.getByText("Профили").closest("li") as HTMLElement;
    expect(within(profiles).getByText("https://profiles.example.com/events")).toBeInTheDocument();
    expect(within(profiles).getByText("user.blocked")).toBeInTheDocument();
    expect(within(profiles).getByText(/только приложение sandbox-bff/)).toBeInTheDocument();
    expect(within(profiles).getByText("включена")).toBeInTheDocument();
    expect(within(profiles).getByText(/Получатель ответил HTTP 503/)).toBeInTheDocument();
    for (const action of ["Выключить", "Перевыпустить ключ", "Удалить"]) {
      expect(within(profiles).getByRole("button", { name: action })).toBeInTheDocument();
    }

    const orders = screen.getByText("Заказы").closest("li") as HTMLElement;
    expect(within(orders).getByText("все события")).toBeInTheDocument();
    expect(within(orders).getByText("выключена")).toBeInTheDocument();
    expect(within(orders).getByText(/ещё не доставлялось/)).toBeInTheDocument();
    expect(within(orders).getByRole("button", { name: "Включить" })).toBeInTheDocument();
    expect(within(orders).queryByText(/Последний сбой/)).toBeNull();
  });

  it("подписок нет — подсказка и кнопка добавления", () => {
    const queryClient = new QueryClient();
    queryClient.setQueryData(subscriptionQueries.list().queryKey, []);

    renderWithProviders(<SubscriptionsPage />, queryClient);

    expect(screen.getByText("Подписок пока нет")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Добавить подписку" })).toBeInTheDocument();
  });
});
