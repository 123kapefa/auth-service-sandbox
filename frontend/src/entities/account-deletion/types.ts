/**
 * Состояние удаления аккаунта (GET /me/account-deletion): none — запроса нет; pending — удаление запланировано, пока аккаунт работает
 * как обычно; blocked — к сроку удаление остановлено: человек единственный админ приложения (blockedApps).
 */
export interface AccountDeletion {
  status: "none" | "pending" | "blocked";
  requestedAt: string | null;
  scheduledAt: string | null;
  /** Сколько дней ждём после запроса (настройка сервиса). */
  graceDays: number;
  blockedApps: string[];
}
