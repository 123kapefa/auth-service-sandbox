import { QueryClient } from "@tanstack/react-query";
import { screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { adminSessionQueries, type AdminSession } from "@/entities/admin-session";
import { projectListQueries, type InstallationProjects } from "@/entities/project-list";
import { renderWithProviders } from "@/test/render";
import { OverviewPage } from "../ui/overview-page";

function renderWith(session: AdminSession, projects: InstallationProjects | null = null) {
  const queryClient = new QueryClient();
  queryClient.setQueryData(adminSessionQueries.me().queryKey, session);
  queryClient.setQueryData(projectListQueries.list().queryKey, projects);
  renderWithProviders(<OverviewPage />, queryClient);
}

describe("OverviewPage", () => {
  it("админ приложения видит своё приложение ссылкой и что прав проекта нет", () => {
    renderWith({
      id: "1",
      phone: "+79990000007",
      activeMode: "customer",
      permissions: ["profile.view"],
      apps: [
        {
          clientId: "manager-1c",
          name: "Менеджер 1С",
          permissions: ["users.roles.manage"],
          viaProject: false,
        },
      ],
    });

    expect(screen.getByRole("link", { name: "Менеджер 1С" })).toHaveAttribute(
      "href",
      "/apps/manager-1c",
    );
    expect(screen.getByText(/как админ приложения/)).toBeInTheDocument();
    expect(screen.getByText(/Прав уровня проекта нет/)).toBeInTheDocument();
  });

  it("на входе сотрудников показан весь список проектов ссылками на их адреса", () => {
    renderWith(
      { id: "1", phone: null, activeMode: "admin", permissions: [], apps: [] },
      {
        staff: true,
        projects: [
          { code: "shop", name: "Магазин", url: "https://shop.company.com" },
          { code: "crm", name: "CRM", url: "https://crm.company.com" },
        ],
      },
    );

    expect(screen.getByRole("link", { name: "Магазин" })).toHaveAttribute(
      "href",
      "https://shop.company.com/admin/",
    );
    expect(screen.getByRole("link", { name: "CRM" })).toHaveAttribute(
      "href",
      "https://crm.company.com/admin/",
    );
  });

  it("в обычном проекте списка проектов нет", () => {
    renderWith({ id: "1", phone: null, activeMode: "admin", permissions: [], apps: [] });

    expect(screen.queryByText("Проекты")).not.toBeInTheDocument();
  });
});
