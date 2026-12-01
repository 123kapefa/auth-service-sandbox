import { queryOptions } from "@tanstack/react-query";
import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type * as InvitationModule from "@/entities/invitation";
import { renderWithProviders } from "@/test/render";
import { invitationSchema } from "../model/schemas";
import { CreateInvitationButton } from "../ui/create-invitation-button";

const create = vi.hoisted(() => vi.fn());
const roles = vi.hoisted(() => vi.fn());
vi.mock("@/entities/invitation", async (original) => {
  const actual = await original<typeof InvitationModule>();
  return {
    ...actual,
    invitationApi: { ...actual.invitationApi, create },
    // Запрос ролей строится внутри сущности из её api, поэтому подменяем сам запрос.
    invitationQueries: {
      ...actual.invitationQueries,
      roles: () => queryOptions({ queryKey: ["test-roles"], queryFn: roles }),
    },
  };
});

const valid = (value: object) =>
  invitationSchema.safeParse({
    channel: "email",
    address: "a@example.com",
    roles: ["operator"],
    days: "",
    ...value,
  }).success;

describe("схема приглашения — как на сервере", () => {
  it("почта, номер, роли и срок", () => {
    expect(valid({})).toBe(true);
    expect(valid({ address: "a@example" })).toBe(false);
    expect(valid({ channel: "phone", address: "+7 (999) 000-00-10" })).toBe(true);
    expect(valid({ channel: "phone", address: "12345" })).toBe(false);
    expect(valid({ channel: "phone", address: "a@example.com" })).toBe(false);
    expect(valid({ roles: [] })).toBe(false);
    expect(valid({ days: "30" })).toBe(true);
    expect(valid({ days: "31" })).toBe(false);
    expect(valid({ days: "0" })).toBe(false);
  });
});

describe("CreateInvitationButton", () => {
  beforeEach(() => {
    roles.mockReset().mockResolvedValue([{ name: "operator", description: null }]);
    create.mockReset().mockResolvedValue({
      invitation: {
        id: "1",
        clientId: "manager-1c",
        roles: ["operator"],
        channel: "email",
        address: "a@example.com",
        status: "pending",
        createdAt: "2026-12-01T10:00:00Z",
        expiresAt: "2026-12-08T10:00:00Z",
        invitedBy: null,
        invitedByName: null,
        acceptedAt: null,
      },
      link: "https://auth.test/auth/invite/tok",
      delivery: "manual",
    });
  });

  it("создаёт приглашение и показывает ссылку один раз", async () => {
    const user = userEvent.setup();
    renderWithProviders(<CreateInvitationButton clientId="manager-1c" />);

    await user.click(screen.getByRole("button", { name: "Пригласить" }));
    await user.type(screen.getByLabelText("Почта"), "a@example.com");
    await user.click(await screen.findByRole("checkbox", { name: /operator/ }));
    await user.click(screen.getByRole("button", { name: "Создать ссылку" }));

    expect(create).toHaveBeenCalledWith("manager-1c", {
      channel: "email",
      address: "a@example.com",
      roles: ["operator"],
      expiresInDays: undefined,
    });
    expect(await screen.findByTestId("invitation-link")).toHaveTextContent(
      "https://auth.test/auth/invite/tok",
    );
    await user.click(screen.getByRole("button", { name: "Я передал ссылку" }));
    expect(screen.queryByTestId("invitation-link")).toBeNull();
  });

  it("без роли — ошибка у поля, запроса нет", async () => {
    const user = userEvent.setup();
    renderWithProviders(<CreateInvitationButton clientId="manager-1c" />);

    await user.click(screen.getByRole("button", { name: "Пригласить" }));
    await user.type(screen.getByLabelText("Почта"), "a@example.com");
    await user.click(screen.getByRole("button", { name: "Создать ссылку" }));

    expect(await screen.findByText("Выберите хотя бы одну роль")).toBeInTheDocument();
    expect(create).not.toHaveBeenCalled();
  });
});
