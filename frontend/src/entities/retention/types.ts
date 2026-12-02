/** Откуда срок: настройки сервиса, очередь событий (секции Outbox и Events) или настройка realm Keycloak. */
export type RetentionSource = "service" | "outbox" | "keycloak";

/** Один вид данных в таблице политики хранения (GET /auth/admin/retention). */
export interface RetentionRule {
  kind: string;
  title: string;
  /** Срок в днях; null — не удаляется (срок выключен) или не удалось узнать. */
  days: number | null;
  source: RetentionSource;
  description: string;
  /** Когда очистка последний раз работала на этой реплике; null — ещё не было или чистит не сервис. */
  lastRunAt: string | null;
  lastDeleted: number | null;
  totalDeleted: number | null;
}

export interface RetentionPolicy {
  /** Фоновая очистка включена. */
  cleanupEnabled: boolean;
  /** Как часто запускается очистка, секунды; 0 — выключена. */
  runEverySeconds: number;
  rules: RetentionRule[];
}
