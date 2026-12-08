/** Приложение проекта (GET /auth/admin/apps). */
export interface ProjectApp {
  code: string;
  name: string;
  /** Адреса, куда приложение возвращает после входа (схема и хост, без пути). */
  webUrls: string[];
  /** Роль, которую получает каждый вошедший; null — нет. */
  defaultRole: string | null;
}

export interface ProjectAppDraft {
  code: string;
  name: string;
  defaultRole?: string;
  webUrls: string[];
}
