/** Разделы кабинета. */
export const accountNav: { to: string; label: string; end?: boolean }[] = [
  { to: "/", label: "Профиль", end: true },
  { to: "/security", label: "Безопасность" },
  { to: "/devices", label: "Устройства" },
  { to: "/delete", label: "Удаление аккаунта" },
];
