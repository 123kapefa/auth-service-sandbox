/** Действия журнала — как AuditActions на сервере, по-русски. */
export const ACTION_LABELS: Record<string, string> = {
  UserRestrictionChanged: "Блокировка аккаунта",
  UserRoleChanged: "Роли пользователя",
  UserAppAccessChanged: "Доступ к приложению",
  UserLoggedOutEverywhere: "«Выйти везде»",
  UserPasswordResetRequested: "Ссылка на смену пароля",
  UserTwoFactorDisabled: "Отключение 2FA",
  UserSignInMethodChanged: "Способ входа",
  UserSignInMethodsReset: "Способы входа по умолчанию",
  UserExternalLoginUnlinked: "Отвязка внешнего входа",
  UserPhoneChanged: "Смена номера",
  UserDataExported: "Выгрузка данных человека",
  PermissionCreated: "Право создано",
  PermissionDeleted: "Право удалено",
  PermissionStepUpChanged: "Подтверждение действия: уровень изменён",
  RoleCreated: "Роль создана",
  RoleUpdated: "Роль изменена",
  RoleDeleted: "Роль удалена",
  ProjectBrandingChanged: "Оформление проекта",
  AppBrandingChanged: "Оформление приложения",
  ProjectAppCreated: "Приложение создано",
  ProjectAppWebChanged: "Приложение: адреса возврата изменены",
  ProjectExternalLoginChanged: "Внешний вход: настройки изменены",
  ProjectCodesChanged: "Коды подтверждения",
  ProjectSignInChanged: "Способы входа",
  ProjectConsentChanged: "Согласие: настройки изменены",
  ProjectSecondFactorChanged: "Второй фактор для администраторов: настройка изменена",
  ProjectPwnedPasswordsChanged: "Проверка паролей по базам утечек: настройка изменена",
  ProjectPhoneChanged: "Поле номера: настройки изменены",
};

export const actionLabel = (action: string) => ACTION_LABELS[action] ?? action;

export const LOGIN_EVENT_LABELS: Record<string, string> = {
  LOGIN: "Вход",
  LOGIN_ERROR: "Ошибка входа",
  LOGOUT: "Выход",
  CUSTOM_REQUIRED_ACTION: "Согласие",
  CUSTOM_REQUIRED_ACTION_ERROR: "Согласие",
};

const show = (value: unknown): string => {
  if (value === null || value === undefined || value === "") {
    return "—";
  }

  if (Array.isArray(value)) {
    return value.length === 0 ? "—" : value.map(show).join(", ");
  }

  if (typeof value === "boolean") {
    return value ? "да" : "нет";
  }

  return typeof value === "object" ? JSON.stringify(value) : String(value);
};

const isChange = (value: unknown): value is { old: unknown; new: unknown } =>
  typeof value === "object" && value !== null && "old" in value && "new" in value;

/**
 * Изменения одной строкой на поле: «поле: было → стало» для { old, new }, иначе «поле: значение». Приложение не
 * повторяется — оно в отдельной колонке.
 */
export function describeChanges(changes: Record<string, unknown>): string[] {
  return Object.entries(changes)
    .filter(([field]) => field !== "app")
    .map(([field, value]) =>
      isChange(value)
        ? `${field}: ${show(value.old)} → ${show(value.new)}`
        : `${field}: ${show(value)}`,
    );
}
