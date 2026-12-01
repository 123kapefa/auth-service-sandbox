import { screen } from "@testing-library/react";
import { QueryClient } from "@tanstack/react-query";
import { describe, expect, it } from "vitest";
import { journalQueries, type LoginEvent } from "@/entities/journal";
import { renderWithProviders } from "@/test/render";
import { LoginEvents } from "../ui/login-events";

const base: LoginEvent = {
  time: "2026-12-01T10:00:00Z",
  type: "LOGIN",
  userId: "u1",
  username: "79990000001",
  ipAddress: "10.0.0.1",
  clientId: "sandbox-bff",
  error: null,
  description: null,
};

describe("журнал входов", () => {
  it("события согласия — с подписью от сервера, остальные — по типу", () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    queryClient.setQueryData(journalQueries.loginEvents("", 1).queryKey, {
      items: [
        {
          ...base,
          type: "CUSTOM_REQUIRED_ACTION",
          description: "Согласие на обработку данных (версия 3)",
        },
        { ...base, type: "CUSTOM_REQUIRED_ACTION", description: "Отказ от согласия" },
        base,
      ],
      page: 1,
      pageSize: 50,
      hasMore: false,
    });

    renderWithProviders(<LoginEvents />, queryClient);

    expect(screen.getByText("Согласие на обработку данных (версия 3)")).toBeInTheDocument();
    expect(screen.getByText("Отказ от согласия")).toBeInTheDocument();
    expect(screen.getByText("Вход")).toBeInTheDocument();
  });
});
