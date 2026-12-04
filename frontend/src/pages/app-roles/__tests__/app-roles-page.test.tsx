import { QueryClient } from "@tanstack/react-query";
import { screen, within } from "@testing-library/react";
import { Route, Routes } from "react-router";
import { describe, expect, it } from "vitest";
import { appCatalogQueries } from "@/entities/app-catalog";
import { renderWithProviders } from "@/test/render";
import { AppRolesPage } from "../ui/app-roles-page";

describe("AppRolesPage", () => {
  it("встроенную роль и системное право удалить нельзя; свои — можно", () => {
    const queryClient = new QueryClient();
    queryClient.setQueryData(appCatalogQueries.roles("").queryKey, [
      { name: "admin", description: "Админ", builtin: true, permissions: ["roles.manage"] },
      { name: "logist", description: null, builtin: false, permissions: [] },
    ]);
    queryClient.setQueryData(appCatalogQueries.permissions("").queryKey, [
      {
        name: "roles.manage",
        description: null,
        source: "code",
        stepUp: "none",
        stepUpDeclared: "none",
        stepUpAdmin: "none",
      },
      {
        name: "orders.export",
        description: null,
        source: "admin",
        stepUp: "recent",
        stepUpDeclared: "none",
        stepUpAdmin: "none",
      },
    ]);

    renderWithProviders(
      <Routes>
        <Route path="*" element={<AppRolesPage />} />
      </Routes>,
      queryClient,
    );

    const item = (text: string) => {
      const found = screen.getAllByText(text)[0]?.closest("li");
      if (!found) {
        throw new Error(`Нет строки «${text}»`);
      }
      return found as HTMLElement;
    };
    expect(within(item("admin")).queryByRole("button", { name: "Удалить" })).toBeNull();
    expect(within(item("logist")).getByRole("button", { name: "Удалить" })).toBeInTheDocument();
    expect(
      within(item("orders.export")).getByRole("button", { name: "Удалить" }),
    ).toBeInTheDocument();
    expect(within(item("без прав")).getByText("logist")).toBeInTheDocument();
  });

  it("у права с подтверждением — метка уровня и список «Подтверждение»", () => {
    const queryClient = new QueryClient();
    queryClient.setQueryData(appCatalogQueries.roles("").queryKey, [
      { name: "admin", description: "Админ", builtin: true, permissions: ["roles.manage"] },
    ]);
    queryClient.setQueryData(appCatalogQueries.permissions("").queryKey, [
      {
        name: "roles.manage",
        description: null,
        source: "code",
        stepUp: "none",
        stepUpDeclared: "none",
        stepUpAdmin: "none",
      },
      {
        name: "orders.cancel",
        description: null,
        source: "code",
        stepUp: "second-factor",
        stepUpDeclared: "recent",
        stepUpAdmin: "second-factor",
      },
    ]);

    renderWithProviders(
      <Routes>
        <Route path="*" element={<AppRolesPage />} />
      </Routes>,
      queryClient,
    );

    const cancel = screen.getAllByText("orders.cancel")[0]?.closest("li") as HTMLElement;
    expect(within(cancel).getByText("второй фактор")).toBeInTheDocument();
    expect(within(cancel).getByLabelText("Подтверждение")).toHaveValue("second-factor");
    // «Не усиливать» снимает только усиление админа — объявленное приложением остаётся, поэтому пункт доступен.
    expect(within(cancel).getByRole("option", { name: "Не усиливать" })).toBeEnabled();
    expect(within(cancel).getByText(/Задано приложением: свежий вход/)).toBeInTheDocument();
    expect(within(cancel).getByText(/Усилено админом: второй фактор/)).toBeInTheDocument();
  });
});
