/** Право приложения (GET /auth/admin/apps/{clientId}/permissions). */
export interface AppPermission {
  name: string;
  description: string | null;
  /** code — объявлено кодом сервиса (не удалить), admin — создано в админке. */
  source: string | null;
  /** Итоговое подтверждение действия (step-up): максимум из объявленного кодом и выставленного админом. */
  stepUp: StepUpLevel;
  /** Минимум, объявленный кодом приложения: ниже него итог опустить нельзя. */
  stepUpDeclared: StepUpLevel;
  /** Усиление админа проекта (none — нет): хранится отдельно и остаётся, если приложение снимет свой уровень. */
  stepUpAdmin: StepUpLevel;
}

/** Подтверждение действия: none — не нужно, recent — недавний вход, second-factor — и второй фактор. */
export type StepUpLevel = "none" | "recent" | "second-factor";

export const STEP_UP_LEVELS: StepUpLevel[] = ["none", "recent", "second-factor"];

export const STEP_UP_LABELS: Record<StepUpLevel, string> = {
  none: "Нет",
  recent: "Свежий вход",
  "second-factor": "Второй фактор",
};

/** Строгость уровня: none < recent < second-factor. */
export const stepUpRank = (level: StepUpLevel): number => STEP_UP_LEVELS.indexOf(level);

/** Роль (режим) приложения и её права (GET /auth/admin/apps/{clientId}/roles). */
export interface AppRole {
  name: string;
  description: string | null;
  /** Встроенная (customer, manager, admin…) — не удалить. */
  builtin: boolean;
  permissions: string[];
}

export interface RoleDraft {
  name: string;
  description: string;
  permissions: string[];
}
