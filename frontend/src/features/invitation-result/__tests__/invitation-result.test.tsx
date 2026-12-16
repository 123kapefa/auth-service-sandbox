import { screen } from "@testing-library/react";
import { QueryClient } from "@tanstack/react-query";
import { describe, expect, it, vi } from "vitest";
import { renderWithProviders } from "@/test/render";
import { InvitationResult } from "../ui/invitation-result";

const render = (route: string, onLogout = vi.fn()) =>
  renderWithProviders(
    <InvitationResult who="+79001112233" onLogout={onLogout} loggingOut={false} />,
    new QueryClient(),
    route,
  );

describe("InvitationResult", () => {
  it("чужая сессия: говорит, кто вошёл, и даёт выйти (20.3)", async () => {
    const onLogout = vi.fn();
    render("/?invitation_error=invitation.address_mismatch", onLogout);

    expect(screen.getByRole("alert")).toHaveTextContent("Вы вошли как +79001112233");
    expect(screen.getByRole("alert")).toHaveTextContent("откройте ссылку приглашения снова");
    screen.getByRole("button", { name: "Выйти" }).click();
    expect(onLogout).toHaveBeenCalledOnce();
  });

  it("адрес приглашения в сообщение не попадает", () => {
    render("/?invitation_error=invitation.address_mismatch&address=other@example.com");

    expect(screen.getByRole("alert")).not.toHaveTextContent("other@example.com");
  });

  it("истёкшее приглашение: объяснение без кнопки выхода", () => {
    render("/?invitation_error=invitation.expired");

    expect(screen.getByRole("alert")).toHaveTextContent("Срок приглашения истёк");
    expect(screen.queryByRole("button", { name: "Выйти" })).not.toBeInTheDocument();
  });

  it("адрес не подтверждён: объяснение про код и выход", () => {
    render("/?invitation_error=invitation.address_not_confirmed");

    expect(screen.getByRole("alert")).toHaveTextContent("войдите по коду");
    expect(screen.getByRole("button", { name: "Выйти" })).toBeInTheDocument();
  });

  it.each(["constructor", "toString", "__proto__"])("служебное имя «%s» в параметре даёт обычный запасной текст", (code) => {
    render(`/?invitation_error=${code}`);

    expect(screen.getByRole("alert")).toHaveTextContent("Приглашение принять не удалось");
  });

  it("принято: сообщение об успехе", () => {
    render("/?invitation=accepted");

    expect(screen.getByRole("status")).toHaveTextContent("Приглашение принято");
  });

  it("без параметров ничего не показывает", () => {
    const { container } = render("/");

    expect(container).toBeEmptyDOMElement();
  });
});
