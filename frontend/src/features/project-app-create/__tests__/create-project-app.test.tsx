import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type * as ProjectAppModule from "@/entities/project-app";
import { renderWithProviders } from "@/test/render";
import { projectAppSchema } from "../model/schemas";
import { CreateProjectAppButton } from "../ui/create-project-app-button";

const create = vi.hoisted(() => vi.fn());
vi.mock("@/entities/project-app", async (original) => {
  const actual = await original<typeof ProjectAppModule>();
  return { ...actual, projectAppApi: { ...actual.projectAppApi, create } };
});

const valid = (values: Partial<Record<"code" | "name" | "defaultRole" | "webUrls", string>>) =>
  projectAppSchema.safeParse({
    code: "orders",
    name: "Заказы",
    defaultRole: "",
    webUrls: "",
    ...values,
  }).success;

describe("правила формы — как на сервере", () => {
  it("код: строчная латиница, цифры и дефис, с буквы, 2–40 знаков", () => {
    expect(valid({ code: "orders" })).toBe(true);
    expect(valid({ code: "order-2" })).toBe(true);
    expect(valid({ code: "Orders" })).toBe(false);
    expect(valid({ code: "a" })).toBe(false);
    expect(valid({ code: "-orders" })).toBe(false);
    expect(valid({ code: "orders-" })).toBe(false);
    expect(valid({ code: "a".repeat(40) })).toBe(true);
    expect(valid({ code: "a".repeat(41) })).toBe(false);
  });

  it("адреса: https без пути, не больше пяти", () => {
    expect(valid({ webUrls: "https://orders.example.com" })).toBe(true);
    expect(valid({ webUrls: "http://localhost:3000" })).toBe(true);
    expect(valid({ webUrls: "https://a.example.com\nhttps://b.example.com" })).toBe(true);
    expect(valid({ webUrls: "https://orders.example.com/app" })).toBe(false);
    expect(valid({ webUrls: "https://*.example.com" })).toBe(false);
    expect(valid({ webUrls: "orders.example.com" })).toBe(false);
    expect(
      valid({
        webUrls: "https://a.io https://b.io https://c.io https://d.io https://e.io https://f.io",
      }),
    ).toBe(false);
  });
});

describe("CreateProjectAppButton", () => {
  beforeEach(() =>
    create.mockReset().mockResolvedValue({
      code: "orders",
      name: "Заказы",
      webUrls: ["https://orders.example.com"],
      defaultRole: "employee",
    }),
  );

  it("создаёт приложение: код, название, роль и адреса списком", async () => {
    const user = userEvent.setup();
    renderWithProviders(<CreateProjectAppButton />);

    await user.click(screen.getByRole("button", { name: "Создать приложение" }));
    await user.type(screen.getByLabelText("Код"), "orders");
    await user.type(screen.getByLabelText("Название"), "Заказы");
    await user.type(screen.getByLabelText(/Роль по умолчанию/), "employee");
    await user.type(screen.getByLabelText(/Адреса приложения/), "https://orders.example.com");
    await user.click(screen.getByRole("button", { name: "Создать" }));

    expect(create).toHaveBeenCalledWith({
      code: "orders",
      name: "Заказы",
      defaultRole: "employee",
      webUrls: ["https://orders.example.com"],
    });
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  it("без роли и адресов — они не отправляются", async () => {
    const user = userEvent.setup();
    renderWithProviders(<CreateProjectAppButton />);

    await user.click(screen.getByRole("button", { name: "Создать приложение" }));
    await user.type(screen.getByLabelText("Код"), "crm");
    await user.type(screen.getByLabelText("Название"), "CRM");
    await user.click(screen.getByRole("button", { name: "Создать" }));

    expect(create).toHaveBeenCalledWith({
      code: "crm",
      name: "CRM",
      defaultRole: undefined,
      webUrls: [],
    });
  });

  it("неверный код — ошибка у поля, запроса нет", async () => {
    const user = userEvent.setup();
    renderWithProviders(<CreateProjectAppButton />);

    await user.click(screen.getByRole("button", { name: "Создать приложение" }));
    await user.type(screen.getByLabelText("Код"), "Orders");
    await user.type(screen.getByLabelText("Название"), "Заказы");
    await user.click(screen.getByRole("button", { name: "Создать" }));

    expect(await screen.findByText(/Строчная латиница/)).toBeInTheDocument();
    expect(create).not.toHaveBeenCalled();
  });
});
