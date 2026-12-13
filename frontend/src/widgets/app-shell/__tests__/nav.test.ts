import { describe, expect, it } from "vitest";
import { accessOf, type AdminSession } from "@/entities/admin-session";
import { navItems } from "../model/nav";

const app = (clientId: string, permissions: string[], viaProject = false) => ({
  clientId,
  name: clientId,
  permissions,
  viaProject,
});
const labels = (session: AdminSession) => navItems(accessOf(session)).map((item) => item.label);
const session = (permissions: string[], apps: AdminSession["apps"] = []): AdminSession => ({
  id: "1",
  phone: null,
  activeMode: null,
  permissions,
  apps,
});

describe("navItems", () => {
  it("админ проекта: пользователи и все приложения", () => {
    const admin = session(
      ["users.view", "users.roles.manage"],
      [
        app("manager-1c", ["users.roles.manage"], true),
        app("sandbox-api", ["users.roles.manage"], true),
      ],
    );

    expect(labels(admin)).toEqual(["Обзор", "Пользователи", "manager-1c", "sandbox-api"]);
  });

  it("сервисы, оформление, вход и коды — только с их правами (админ проекта)", () => {
    expect(
      labels(session(["users.view", "services.manage", "branding.manage", "sign-in.manage"])),
    ).toEqual([
      "Обзор",
      "Пользователи",
      "Сервисы",
      "Подписки",
      "Оформление",
      "Вход и коды",
      "Согласие",
    ]);
    expect(labels(session(["users.view", "services.manage"]))).not.toContain("Оформление");
    expect(labels(session(["users.view", "branding.manage"]))).not.toContain("Вход и коды");
  });

  it("журнал и хранение данных проекта — по audit.view; приложение только с журналом — тоже в меню", () => {
    expect(labels(session(["audit.view"], [app("manager-1c", ["audit.view"])]))).toEqual([
      "Обзор",
      "Журнал",
      "Хранение данных",
      "manager-1c",
    ]);
    expect(labels(session(["users.view"]))).not.toContain("Хранение данных");
  });

  it("админ приложения: только своё приложение", () => {
    expect(labels(session(["profile.view"], [app("manager-1c", ["users.roles.manage"])]))).toEqual([
      "Обзор",
      "manager-1c",
    ]);
  });

  it("приложение, где можно только менять роли, — тоже в меню", () => {
    expect(labels(session(["profile.view"], [app("manager-1c", ["roles.manage"])]))).toEqual([
      "Обзор",
      "manager-1c",
    ]);
  });

  it("менеджер: пользователи; приложение без ролей и их выдачи в меню не попадает", () => {
    expect(
      labels(session(["users.view", "users.block"], [app("sandbox-api", ["users.block"], true)])),
    ).toEqual(["Обзор", "Пользователи"]);
  });

  it("«Приложения» — только с apps.manage, не путается с пунктами самих приложений", () => {
    const admin = session(
      ["users.view", "apps.manage"],
      [app("orders", ["users.roles.manage"], true)],
    );

    expect(labels(admin)).toEqual(["Обзор", "Пользователи", "Приложения", "orders"]);
    expect(labels(session(["users.view"]))).not.toContain("Приложения");
    const item = navItems(accessOf(admin)).find((entry) => entry.label === "Приложения");
    expect(item).toMatchObject({ to: "/apps", end: true });
  });

  it("«Внешний вход» — только с external-login.manage", () => {
    expect(labels(session(["users.view", "external-login.manage"]))).toEqual([
      "Обзор",
      "Пользователи",
      "Внешний вход",
    ]);
    expect(labels(session(["users.view"]))).not.toContain("Внешний вход");
    const item = navItems(accessOf(session(["external-login.manage"]))).find(
      (entry) => entry.label === "Внешний вход",
    );
    expect(item).toMatchObject({ to: "/external-login" });
  });

  it("вход сотрудников: только «Команда» и журнал, без настроек проектов", () => {
    const main = session(
      ["users.view", "audit.view", "users.roles.manage", "sign-in.manage", "branding.manage"],
      [app("auth-api", ["users.roles.manage"], true)],
    );

    expect(navItems(accessOf(main), true).map((item) => item.label)).toEqual([
      "Обзор",
      "Команда",
      "Журнал",
    ]);
  });
});
