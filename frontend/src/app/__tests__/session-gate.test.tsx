import { screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { adminSessionApi } from "@/entities/admin-session";
import { projectListApi } from "@/entities/project-list";
import { renderWithProviders } from "@/test/render";
import { SessionGate } from "../session-gate";

vi.mock("@/widgets/app-shell", () => ({ AppShell: () => <div>каркас админки</div> }));

afterEach(() => {
  vi.restoreAllMocks();
});

const session = {
  id: "u1",
  phone: null,
  activeMode: "admin",
  permissions: [] as string[],
  apps: [],
};

describe("SessionGate", () => {
  it("во входе сотрудников человек без прав видит «Нет доступа», а не пустой каркас (20.8)", async () => {
    vi.spyOn(adminSessionApi, "me").mockResolvedValue(session);
    vi.spyOn(projectListApi, "list").mockResolvedValue({
      staff: true,
      projects: [{ code: "shop", name: "Магазин", url: "https://shop.company.com/" }],
    });
    renderWithProviders(<SessionGate />);

    expect(await screen.findByText("Нет доступа к админке")).toBeInTheDocument();
    expect(screen.queryByText("каркас админки")).not.toBeInTheDocument();
  });

  it("во входе сотрудников человек с правами видит каркас", async () => {
    vi.spyOn(adminSessionApi, "me").mockResolvedValue({ ...session, permissions: ["users.view"] });
    vi.spyOn(projectListApi, "list").mockResolvedValue({ staff: true, projects: [] });
    renderWithProviders(<SessionGate />);

    expect(await screen.findByText("каркас админки")).toBeInTheDocument();
  });
});
