import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type * as UserModule from "@/entities/user";
import { type UserDetail } from "@/entities/user";
import { EnvelopeError } from "@/shared/api";
import { renderWithProviders } from "@/test/render";
import { changePhoneSchema } from "../model/schemas";
import { ChangePhone } from "../ui/change-phone";

const toast = vi.hoisted(() => ({ success: vi.fn(), error: vi.fn(), warning: vi.fn() }));
vi.mock("sonner", () => ({ toast }));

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

  it("слишком длинная строка — ошибка на номере, как у сервера (до 32 символов)", () => {
    const long = `+7 999 000-00-42${" ".repeat(20)}`;
    const result = changePhoneSchema.safeParse({ phone: long + "1", confirm: long + "1" });
    expect(result.success).toBe(false);
    expect(result.error?.issues[0]?.path).toEqual(["phone"]);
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
  beforeEach(() => {
    toast.success.mockReset();
    toast.error.mockReset();
    toast.warning.mockReset();
    changePhone.mockReset().mockResolvedValue({ user, notice: "email", sessionsEnded: true });
  });

  async function submitNewPhone(actor: ReturnType<typeof userEvent.setup>) {
    renderWithProviders(<ChangePhone user={user} blocked={null} />);
    await actor.click(screen.getByRole("button", { name: "Сменить номер" }));
    const dialog = await screen.findByRole("dialog", { name: "Сменить номер телефона?" });
    await actor.type(within(dialog).getByLabelText("Новый номер"), "89990000042");
    await actor.type(within(dialog).getByLabelText("Повторите номер"), "89990000042");
    await actor.click(within(dialog).getByRole("button", { name: "Сменить номер" }));
  }

  const rejected = (code: string, message: string, status = 409) =>
    new EnvelopeError(
      { type: status === 403 ? "AUTHORIZATION" : "CONFLICT", messages: [{ code, message }] },
      status,
    );

  it("всё прошло — короткое «Номер изменён» без предупреждений", async () => {
    await submitNewPhone(userEvent.setup());

    await waitFor(() => expect(toast.success).toHaveBeenCalledWith("Номер изменён"));
    expect(toast.warning).not.toHaveBeenCalled();
  });

  it("нет подтверждённой почты — админ видит, что письмо человеку не ушло", async () => {
    changePhone.mockResolvedValue({ user, notice: "no_email", sessionsEnded: true });
    await submitNewPhone(userEvent.setup());

    await waitFor(() =>
      expect(toast.warning).toHaveBeenCalledWith(
        "Номер изменён",
        expect.objectContaining({
          description: expect.stringContaining("нет подтверждённой почты") as string,
        }),
      ),
    );
    expect(toast.success).not.toHaveBeenCalled();
  });

  it("письмо не удалось отправить — предупреждение", async () => {
    changePhone.mockResolvedValue({ user, notice: "failed", sessionsEnded: true });
    await submitNewPhone(userEvent.setup());

    await waitFor(() =>
      expect(toast.warning).toHaveBeenCalledWith(
        "Номер изменён",
        expect.objectContaining({
          description: expect.stringContaining("не удалось отправить") as string,
        }),
      ),
    );
  });

  it("сессии не завершились — успех с предупреждением про «Выйти везде»", async () => {
    changePhone.mockResolvedValue({ user, notice: "email", sessionsEnded: false });
    await submitNewPhone(userEvent.setup());

    await waitFor(() =>
      expect(toast.warning).toHaveBeenCalledWith(
        "Номер изменён",
        expect.objectContaining({
          description: expect.stringContaining("Выйти везде") as string,
        }),
      ),
    );
    expect(toast.error).not.toHaveBeenCalled();
  });

  it.each([
    ["users.phone_taken", "Этот номер уже занят другим аккаунтом."],
    ["users.phone_too_often", "Номер меняли меньше суток назад: снова можно после 2026-12-03."],
    ["users.staff_forbidden", "Номер сотрудника за него не меняется."],
  ])(
    "ошибка %s — сообщение сервиса в уведомлении, окно остаётся открытым",
    async (code, message) => {
      changePhone.mockRejectedValue(rejected(code, message));
      await submitNewPhone(userEvent.setup());

      await waitFor(() =>
        expect(toast.error).toHaveBeenCalledWith("Ошибка: смена номера", { description: message }),
      );
      expect(screen.getByRole("dialog")).toBeInTheDocument();
      expect(toast.success).not.toHaveBeenCalled();
    },
  );

  it("нужен повторный вход — уведомление с кнопкой «Войти заново»", async () => {
    changePhone.mockRejectedValue(
      rejected("auth.reauthentication_required", "Подтвердите, что это вы", 403),
    );
    await submitNewPhone(userEvent.setup());

    await waitFor(() =>
      expect(toast.error).toHaveBeenCalledWith(
        "Ошибка: смена номера",
        expect.objectContaining({
          action: expect.objectContaining({ label: "Войти заново" }) as object,
        }),
      ),
    );
  });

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
