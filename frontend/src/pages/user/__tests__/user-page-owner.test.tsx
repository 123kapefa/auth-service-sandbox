import { QueryClient } from "@tanstack/react-query";
import { screen } from "@testing-library/react";
import { Route, Routes } from "react-router";
import { describe, expect, it } from "vitest";
import { adminSessionQueries } from "@/entities/admin-session";
import { type UserDetail, userQueries } from "@/entities/user";
import { renderWithProviders } from "@/test/render";
import { UserPage } from "../ui/user-page";

const USER: UserDetail = {
  id: "u1",
  username: "owner@example.com",
  phone: null,
  email: "owner@example.com",
  role: "admin",
  availableRoles: ["admin"],
  activeMode: "admin",
  createdAt: "2026-12-06T12:00:00Z",
  isRestricted: false,
  restrictionReason: null,
  restrictedAt: null,
  hasPassword: true,
  lastLoginAt: null,
  hasTwoFactor: true,
  consent: null,
  deletionScheduledAt: null,
};

function render(user: UserDetail) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  queryClient.setQueryData(adminSessionQueries.me().queryKey, {
    id: "me",
    phone: null,
    activeMode: "admin",
    permissions: ["users.view"],
    apps: [],
  });
  queryClient.setQueryData(userQueries.detail("u1").queryKey, user);
  return renderWithProviders(
    <Routes>
      <Route path="/users/:userId" element={<UserPage />} />
    </Routes>,
    queryClient,
    "/users/u1",
  );
}

describe("UserPage: защищённый владелец", () => {
  it("у защищённого владельца в карточке есть метка с пояснением", () => {
    render({ ...USER, ownerProtected: true });

    const badge = screen.getByText("защищённый владелец");
    expect(badge).toBeInTheDocument();
    expect(badge.getAttribute("title")).toMatch(/Снять защиту может только тот, у кого есть доступ к серверу/);
  });

  it("у обычного админа метки нет", () => {
    render(USER);

    expect(screen.queryByText("защищённый владелец")).toBeNull();
  });
});
