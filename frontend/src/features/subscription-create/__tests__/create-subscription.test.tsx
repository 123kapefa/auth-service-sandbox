import { QueryClient } from "@tanstack/react-query";
import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type * as SubscriptionModule from "@/entities/event-subscription";
import { subscriptionQueries } from "@/entities/event-subscription";
import { renderWithProviders } from "@/test/render";
import { subscriptionSchema } from "../model/schemas";
import { CreateSubscriptionButton } from "../ui/create-subscription-button";

const create = vi.hoisted(() => vi.fn());
vi.mock("@/entities/event-subscription", async (original) => {
  const actual = await original<typeof SubscriptionModule>();
  return { ...actual, subscriptionApi: { ...actual.subscriptionApi, create } };
});

describe("адрес подписки — вид проверяется в форме, допустимость по сети — на сервере", () => {
  const valid = (url: string) =>
    subscriptionSchema.safeParse({ name: "x", url, app: "", eventTypes: [] }).success;

  it("принимает http(s)-адреса без пробелов", () => {
    expect(valid("https://profiles.example.com/events")).toBe(true);
    expect(valid("http://hooks.local:8080/e?x=1")).toBe(true);
    expect(valid("profiles.example.com/events")).toBe(false);
    expect(valid("ftp://profiles.example.com")).toBe(false);
    expect(valid("https://a b")).toBe(false);
    expect(valid("")).toBe(false);
  });
});

describe("CreateSubscriptionButton", () => {
  beforeEach(() =>
    create.mockReset().mockResolvedValue({
      subscription: {
        id: "1",
        name: "Профили",
        url: "https://profiles.example.com/events",
        eventTypes: ["user.blocked"],
        app: null,
        enabled: true,
        secretVersion: 1,
        createdAt: "2026-12-01T09:00:00Z",
        lastSuccessAt: null,
        lastFailureAt: null,
        lastError: null,
      },
      secret: "whsec_s3cr3t",
    }),
  );

  const render = () => {
    const queryClient = new QueryClient();
    queryClient.setQueryData(subscriptionQueries.eventTypes().queryKey, [
      { type: "user.blocked", description: "Пользователь заблокирован" },
      { type: "user.created", description: "Пользователь создан" },
    ]);
    return renderWithProviders(<CreateSubscriptionButton />, queryClient);
  };

  it("создаёт подписку с отмеченными событиями и показывает ключ один раз", async () => {
    const user = userEvent.setup();
    render();

    await user.click(screen.getByRole("button", { name: "Добавить подписку" }));
    await user.type(screen.getByLabelText("Название"), "Профили");
    await user.type(
      screen.getByLabelText("Адрес получателя"),
      "https://profiles.example.com/events",
    );
    await user.click(screen.getByRole("checkbox", { name: /user\.blocked/ }));
    await user.click(screen.getByRole("button", { name: "Создать подписку" }));

    expect(create).toHaveBeenCalledWith({
      name: "Профили",
      url: "https://profiles.example.com/events",
      app: null,
      eventTypes: ["user.blocked"],
    });
    expect(
      await screen.findByTestId("subscription-secret", {}, { timeout: 4000 }),
    ).toHaveTextContent("whsec_s3cr3t");

    await user.click(screen.getByRole("button", { name: "Я сохранил ключ" }));
    expect(screen.queryByTestId("subscription-secret")).toBeNull();
  });

  it("адрес не по форме — ошибка у поля, запроса нет", async () => {
    const user = userEvent.setup();
    render();

    await user.click(screen.getByRole("button", { name: "Добавить подписку" }));
    await user.type(screen.getByLabelText("Название"), "Профили");
    await user.type(screen.getByLabelText("Адрес получателя"), "profiles.example.com");
    await user.click(screen.getByRole("button", { name: "Создать подписку" }));

    expect(await screen.findByText(/Адрес вида https/, {}, { timeout: 4000 })).toBeInTheDocument();
    expect(create).not.toHaveBeenCalled();
  });
});
