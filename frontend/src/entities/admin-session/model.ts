import { type AdminSession } from "./types";

/** Права сервиса входа, от которых зависят разделы админки (AuthServicePermissions на сервере). */
export const Permissions = {
  usersView: "users.view",
  usersBlock: "users.block",
  usersRolesManage: "users.roles.manage",
  usersSessionsManage: "users.sessions.manage",
  usersCredentialsManage: "users.credentials.manage",
  usersPhoneChange: "users.phone.change",
  auditView: "audit.view",
  rolesManage: "roles.manage",
  servicesManage: "services.manage",
  brandingManage: "branding.manage",
  signInManage: "sign-in.manage",
  appsManage: "apps.manage",
  externalLoginManage: "external-login.manage",
  invitationsManage: "invitations.manage",
} as const;

/** Что вызвавшему видно в админке. Только для интерфейса — доступ проверяет сервер. */
export function accessOf(session: AdminSession) {
  const project = new Set(session.permissions);
  return {
    /** Пользователи проекта: поиск, карточка, блокировка… */
    projectUsers: project.has(Permissions.usersView),
    /** Журнал всего проекта. */
    projectAudit: project.has(Permissions.auditView),
    /** Сервисы проекта и их ключи доступа — только админ проекта. */
    projectServices: project.has(Permissions.servicesManage),
    /** Оформление страниц входа — только админ проекта. */
    projectBranding: project.has(Permissions.brandingManage),
    /** Вход и коды: способы входа проекта, каналы и лимиты кодов — только админ проекта. */
    projectSignIn: project.has(Permissions.signInManage),
    /** Создать приложение и сменить адреса возврата — только админ проекта. */
    projectApps: project.has(Permissions.appsManage),
    /** Внешний вход (Яндекс ID): настроить, включить и выключить — только админ проекта. */
    projectExternalLogin: project.has(Permissions.externalLoginManage),
    /** Приложения под управлением (у админа приложения — только своё). */
    apps: session.apps,
    /** Есть ли что делать в админке вообще. */
    any:
      project.has(Permissions.usersView) ||
      project.has(Permissions.auditView) ||
      project.has(Permissions.servicesManage) ||
      project.has(Permissions.brandingManage) ||
      project.has(Permissions.signInManage) ||
      project.has(Permissions.appsManage) ||
      project.has(Permissions.externalLoginManage) ||
      project.has(Permissions.invitationsManage) ||
      project.has(Permissions.rolesManage) ||
      session.apps.length > 0,
  };
}

export type AdminAccess = ReturnType<typeof accessOf>;
