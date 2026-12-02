import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type * as UserModule from "@/entities/user";
import { type UserDetail } from "@/entities/user";
import { renderWithProviders } from "@/test/render";
import { changePhoneSchema } from "../model/schemas";
import { ChangePhone } from "../ui/change-phone";

const changePhone = vi.hoisted(() => vi.fn());
vi.mock("@/entities/user", async (original) => {
  const actual = await original<typeof UserModule>();
  return { ...actual, userApi: { ...actual.userApi, changePhone } };
});

const user: UserDetail = {
  id: "u1",
  username: "79990000001",
  phone: "+79990000001",
  email: "customer@sandbox.test",
  role: "customer",
  createdAt: "2026-01-01T00:00:00Z",
  isRestricted: false,
  restrictionReason: null,
  restrictedAt: null,
  availableRoles: ["customer"],
  activeMode: "customer",
  hasPassword: true,
  lastLoginAt: null,
  hasTwoFactor: false,
  consent: null,
  deletionScheduledAt: null,
};

describe("схема смены номера", () => {
  it("номер настоящий и повторён верно, в любом виде", () => {
    expect(
      changePhoneSchema.safeParse({ phone: "+7 999 000-00-42", confirm: "89990000042" }).success,
    ).toBe(true);
  });

  it("не номер и несовпадение — ошибки на своих полях", () => {
    const invalid = changePhoneSchema.safeParse({ phone: "abc", confirm: "abc" });
    expect(invalid.success).toBe(false);
    expect(invalid.error?.issues[0]?.path).toEqual(["phone"]);

    const mismatch = changePhoneSchema.safeParse({ phone: "89990000042", confirm: "89990000043" });
    expect(mismatch.success).toBe(false);
    expect(mismatch.error?.issues[0]?.path).toEqual(["confirm"]);
  });
});

describe("ChangePhone", () => {
  beforeEach(() => changePhone.mockReset().mockResolvedValue(user));

  it("номер вводится дважды; запрос уходит с введённым номером", async () => {
    const actor = userEvent.setup();
    renderWithProviders(<ChangePhone user={user} blocked={null} />);

    await actor.click(screen.getByRole("button", { name: "Сменить номер" }));
    const dialog = await screen.findByRole("dialog", { name: "Сменить номер телефона?" });
    expect(within(dialog).getByText(/Сейчас: \+79990000001/)).toBeInTheDocument();
    await actor.type(within(dialog).getByLabelText("Новый номер"), "+7 999 000-00-42");
    await actor.type(within(dialog).getByLabelText("Повторите номер"), "+7 999 000-00-42");
    await actor.click(within(dialog).getByRole("button", { name: "Сменить номер" }));

    await waitFor(() => expect(changePhone).toHaveBeenCalledWith("u1", "+7 999 000-00-42"));
  });

  it("номера не совпадают — запроса нет, видна ошибка", async () => {
    const actor = userEvent.setup();
    renderWithProviders(<ChangePhone user={user} blocked={null} />);

    await actor.click(screen.getByRole("button", { name: "Сменить номер" }));
    const dialog = await screen.findByRole("dialog");
    await actor.type(within(dialog).getByLabelText("Новый номер"), "89990000042");
    await actor.type(within(dialog).getByLabelText("Повторите номер"), "89990000043");
    await actor.click(within(dialog).getByRole("button", { name: "Сменить номер" }));

    expect(await within(dialog).findByText("Номера не совпадают")).toBeInTheDocument();
    expect(changePhone).not.toHaveBeenCalled();
  });

  it("себе — кнопка неактивна с причиной", () => {
    renderWithProviders(<ChangePhone user={user} blocked="Свой номер меняйте в кабинете." />);

    expect(screen.getByRole("button", { name: "Сменить номер" })).toBeDisabled();
    expect(screen.getByText("Свой номер меняйте в кабинете.")).toBeInTheDocument();
  });
});
