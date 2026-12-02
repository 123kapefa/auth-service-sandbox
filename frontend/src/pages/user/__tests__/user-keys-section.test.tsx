import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { type UserDetail } from "@/entities/user";
import { UserKeysSection } from "../ui/user-keys-section";

const BASE: UserDetail = {
  id: "u1",
  username: "79990000001",
  phone: "+79990000001",
  email: null,
  role: "customer",
  createdAt: "2026-01-01T00:00:00Z",
  isRestricted: false,
  restrictionReason: null,
  restrictedAt: null,
  availableRoles: ["customer"],
  activeMode: "customer",
  hasPassword: true,
  lastLoginAt: null,
  hasTwoFactor: true,
  consent: null,
  deletionScheduledAt: null,
};

describe("UserKeysSection", () => {
  it("названия ключей и сколько кодов осталось", () => {
    render(
      <UserKeysSection
        user={{
          ...BASE,
          passkeys: [
            { label: "MacBook", createdAt: "2026-10-01T10:00:00Z" },
            { label: null, createdAt: "2026-10-02T10:00:00Z" },
          ],
          recoveryCodes: { createdAt: "2026-10-03T10:00:00Z", remaining: 8, total: 10 },
        }}
      />,
    );

    expect(screen.getByText("MacBook")).toBeInTheDocument();
    expect(screen.getByText("без названия")).toBeInTheDocument();
    expect(screen.getByText("осталось 8 из 10")).toBeInTheDocument();
    expect(screen.queryByText("закончились")).not.toBeInTheDocument();
  });

  it('пустая подпись ("" или пробелы) — «без названия», как и null; длинная — переносится', () => {
    const long = "К".repeat(120);
    render(
      <UserKeysSection
        user={{
          ...BASE,
          passkeys: [
            { label: "", createdAt: "2026-10-01T10:00:00Z" },
            { label: "   ", createdAt: "2026-10-02T10:00:00Z" },
            { label: long, createdAt: "2026-10-03T10:00:00Z" },
          ],
        }}
      />,
    );

    expect(screen.getAllByText("без названия")).toHaveLength(2);
    expect(screen.getByText(long)).toHaveClass("break-words");
  });

  it("ничего нет — «нет»; старый ответ без полей не ломает карточку", () => {
    render(<UserKeysSection user={BASE} />);

    expect(screen.getAllByText("нет")).toHaveLength(2);
  });

  it("коды закончились — метка; счётчик неизвестен — так и пишем", () => {
    const { rerender } = render(
      <UserKeysSection
        user={{
          ...BASE,
          recoveryCodes: { createdAt: "2026-10-03T10:00:00Z", remaining: 0, total: 10 },
        }}
      />,
    );
    expect(screen.getByText("закончились")).toBeInTheDocument();

    rerender(
      <UserKeysSection
        user={{
          ...BASE,
          recoveryCodes: { createdAt: "2026-10-03T10:00:00Z", remaining: null, total: null },
        }}
      />,
    );
    expect(screen.getByText("осталось неизвестно")).toBeInTheDocument();
  });
});
