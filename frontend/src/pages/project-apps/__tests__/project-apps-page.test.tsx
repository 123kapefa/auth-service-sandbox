import { QueryClient } from "@tanstack/react-query";
import { screen, within } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { projectAppQueries } from "@/entities/project-app";
import { renderWithProviders } from "@/test/render";
import { ProjectAppsPage } from "../ui/project-apps-page";

describe("ProjectAppsPage", () => {
  it("приложения с адресами и ролью по умолчанию; у каждого — «Адреса»; сверху — «Создать приложение»", () => {
    const queryClient = new QueryClient();
    queryClient.setQueryData(projectAppQueries.list().queryKey, [
      {
        code: "orders",
        name: "Заказы",
        webUrls: ["https://orders.example.com"],
        defaultRole: "employee",
      },
      { code: "crm", name: "CRM", webUrls: [], defaultRole: null },
    ]);

    renderWithProviders(<ProjectAppsPage />, queryClient);

    expect(screen.getByRole("button", { name: "Создать приложение" })).toBeInTheDocument();
    const orders = screen.getByText("Заказы").closest("li") as HTMLElement;
    expect(within(orders).getByText("orders")).toBeInTheDocument();
    expect(within(orders).getByText("https://orders.example.com")).toBeInTheDocument();
    expect(within(orders).getByText("employee")).toBeInTheDocument();
    expect(within(orders).getByRole("button", { name: "Адреса" })).toBeInTheDocument();

    const crm = screen.getByText("CRM").closest("li") as HTMLElement;
    expect(within(crm).getByText(/адресов нет/)).toBeInTheDocument();
  });

  it("приложений нет — подсказка", () => {
    const queryClient = new QueryClient();
    queryClient.setQueryData(projectAppQueries.list().queryKey, []);

    renderWithProviders(<ProjectAppsPage />, queryClient);

    expect(screen.getByText("Приложений пока нет")).toBeInTheDocument();
  });
});
