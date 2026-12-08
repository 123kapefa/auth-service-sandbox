import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type * as ProjectAppModule from "@/entities/project-app";
import { renderWithProviders } from "@/test/render";
import { EditWebUrlsButton } from "../ui/edit-web-urls-button";

const setWebUrls = vi.hoisted(() => vi.fn());
vi.mock("@/entities/project-app", async (original) => {
  const actual = await original<typeof ProjectAppModule>();
  return { ...actual, projectAppApi: { ...actual.projectAppApi, setWebUrls } };
});

const app = {
  code: "orders",
  name: "Заказы",
  webUrls: ["https://old.example.com"],
  defaultRole: null,
};

describe("EditWebUrlsButton", () => {
  beforeEach(() => setWebUrls.mockReset().mockResolvedValue(app));

  it("показывает текущие адреса и сохраняет новый список целиком", async () => {
    const user = userEvent.setup();
    renderWithProviders(<EditWebUrlsButton app={app} />);

    await user.click(screen.getByRole("button", { name: "Адреса" }));
    const field = screen.getByLabelText("Адреса");
    expect(field).toHaveValue("https://old.example.com");
    await user.clear(field);
    await user.type(field, "https://new.example.com{Enter}https://other.example.com");
    await user.click(screen.getByRole("button", { name: "Сохранить" }));

    expect(setWebUrls).toHaveBeenCalledWith("orders", [
      "https://new.example.com",
      "https://other.example.com",
    ]);
  });

  it("пустой список не отправляется: нужен хотя бы один адрес", async () => {
    const user = userEvent.setup();
    renderWithProviders(<EditWebUrlsButton app={app} />);

    await user.click(screen.getByRole("button", { name: "Адреса" }));
    await user.clear(screen.getByLabelText("Адреса"));
    await user.click(screen.getByRole("button", { name: "Сохранить" }));

    expect(await screen.findByText("Нужен хотя бы один адрес")).toBeInTheDocument();
    expect(setWebUrls).not.toHaveBeenCalled();
  });

  it("опасный адрес с путём не отправляется", async () => {
    const user = userEvent.setup();
    renderWithProviders(<EditWebUrlsButton app={app} />);

    await user.click(screen.getByRole("button", { name: "Адреса" }));
    const field = screen.getByLabelText("Адреса");
    await user.clear(field);
    await user.type(field, "https://evil.example.com/x");
    await user.click(screen.getByRole("button", { name: "Сохранить" }));

    expect(await screen.findByText(/без пути и параметров/)).toBeInTheDocument();
    expect(setWebUrls).not.toHaveBeenCalled();
  });
});
