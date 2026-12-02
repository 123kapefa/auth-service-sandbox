import { QueryClient } from "@tanstack/react-query";
import { screen, within } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { retentionQueries, type RetentionPolicy } from "@/entities/retention";
import { renderWithProviders } from "@/test/render";
import { RetentionPage } from "../ui/retention-page";

const POLICY: RetentionPolicy = {
  cleanupEnabled: true,
  runEverySeconds: 3600,
  rules: [
    {
      kind: "audit",
      title: "Журнал действий",
      days: 365,
      source: "service",
      description: "Записи о действиях сотрудников.",
      lastRunAt: "2026-12-02T10:00:00Z",
      lastDeleted: 12,
      totalDeleted: 40,
    },
    {
      kind: "invitations",
      title: "Приглашения сотрудников",
      days: null,
      source: "service",
      description: "Принятые и просроченные приглашения.",
      lastRunAt: null,
      lastDeleted: null,
      totalDeleted: null,
    },
    {
      kind: "outbox_delivered",
      title: "Очередь событий: доставленные",
      days: 7,
      source: "outbox",
      description: "Доставленные подписчикам события.",
      lastRunAt: null,
      lastDeleted: null,
      totalDeleted: null,
    },
    {
      kind: "keycloak_events",
      title: "События входа Keycloak",
      days: 30,
      source: "keycloak",
      description: "Входы, ошибки входа и выходы.",
      lastRunAt: null,
      lastDeleted: null,
      totalDeleted: null,
    },
  ],
};

function render(policy: RetentionPolicy) {
  const queryClient = new QueryClient();
  queryClient.setQueryData(retentionQueries.policy().queryKey, policy);
  return renderWithProviders(<RetentionPage />, queryClient);
}

const rowOf = (title: string) => screen.getByText(title).closest("tr") as HTMLElement;

describe("RetentionPage", () => {
  it("таблица: вид данных, срок, откуда срок; без полей для правки", () => {
    render(POLICY);

    expect(screen.getByRole("heading", { name: "Хранение данных" })).toBeInTheDocument();
    expect(screen.getByText(/запускается раз в 1 ч/)).toBeInTheDocument();
    const audit = rowOf("Журнал действий");
    expect(within(audit).getByText("365 дн.")).toBeInTheDocument();
    expect(within(audit).getByText("Настройки сервиса")).toBeInTheDocument();
    expect(within(rowOf("Очередь событий: доставленные")).getByText("7 дн.")).toBeInTheDocument();
    expect(
      within(rowOf("Очередь событий: доставленные")).getByText("Очередь событий"),
    ).toBeInTheDocument();
    expect(within(rowOf("События входа Keycloak")).getByText("Keycloak")).toBeInTheDocument();
    expect(screen.queryByRole("button")).not.toBeInTheDocument();
    expect(screen.queryByRole("textbox")).not.toBeInTheDocument();
  });

  it("выключенный срок — «не удаляется»; последняя очистка — число удалённых, иначе прочерк", () => {
    render(POLICY);

    expect(within(rowOf("Приглашения сотрудников")).getByText("не удаляется")).toBeInTheDocument();
    expect(within(rowOf("Приглашения сотрудников")).getByText("—")).toBeInTheDocument();
    expect(
      within(rowOf("Журнал действий")).getByText("удалено 12, всего с запуска 40"),
    ).toBeInTheDocument();
  });

  it("очистка выключена — об этом сказано", () => {
    render({ ...POLICY, cleanupEnabled: false, runEverySeconds: 0 });

    expect(screen.getByText(/Фоновая очистка выключена/)).toBeInTheDocument();
  });

  it("период очистки: минуты и секунды", () => {
    render({ ...POLICY, runEverySeconds: 300 });
    expect(screen.getByText(/раз в 5 мин/)).toBeInTheDocument();
  });
});
