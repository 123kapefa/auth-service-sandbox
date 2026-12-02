import { toast } from "sonner";
import { getErrorCode, getErrorMessage } from "@/shared/api";
import { loginUrl } from "@/shared/config/routes";

/** Код сервиса: действие требует недавнего входа (выдать роль с управлением ролями, отключить 2FA). */
export const REAUTHENTICATION_REQUIRED = "auth.reauthentication_required";

/**
 * Ошибка действия — уведомлением «Ошибка {действия}: …». Нужен повторный вход — с кнопкой «Войти заново»: Keycloak
 * спросит пароль (и код 2FA), потом вернёт сюда же.
 */
export function notifyError(action: string, error: unknown): void {
  if (getErrorCode(error) === REAUTHENTICATION_REQUIRED) {
    toast.error(`Ошибка: ${action}`, {
      description: "Подтвердите, что это вы: войдите заново и повторите действие.",
      action: {
        label: "Войти заново",
        onClick: () => window.location.assign(loginUrl(window.location.pathname, true)),
      },
      duration: 15_000,
    });
    return;
  }

  toast.error(`Ошибка: ${action}`, { description: getErrorMessage(error, "Попробуйте ещё раз") });
}

/** Успех — коротко, без «успешно». */
export function notifyDone(message: string): void {
  toast.success(message);
}

/** Итог побочных шагов действия поддержки: уведомление человеку и завершение его сессий (ответ сервера: notice, sessionsEnded). */
export interface SupportOutcome {
  /** email или sms — отправлено; no_email — слать некуда; failed — отправить не удалось. */
  notice: "email" | "sms" | "no_email" | "failed";
  /** false — сессии человека завершить не удалось. */
  sessionsEnded: boolean;
}

/** Тексты предупреждений о том, что человек не уведомлён (разные у смены номера — письмо, и отвязки входа — письмо или SMS). */
export interface NoticeWarnings {
  noEmail: string;
  failed: string;
}

/**
 * Действие поддержки сделано; всё прошло — коротко, а если человека не уведомили или сессии не завершились — предупреждение
 * с причиной и тем, что делать (админ должен это видеть, а не только журнал).
 */
export function notifySupportOutcome(
  done: string,
  outcome: SupportOutcome,
  warnings: NoticeWarnings,
): void {
  const problems: string[] = [];
  if (outcome.notice === "no_email") {
    problems.push(warnings.noEmail);
  } else if (outcome.notice === "failed") {
    problems.push(warnings.failed);
  }
  if (!outcome.sessionsEnded) {
    problems.push(
      "Сессии человека завершить не удалось: старые сессии ещё могут быть открыты. Повторите действием «Выйти везде» в карточке.",
    );
  }

  if (problems.length === 0) {
    toast.success(done);
    return;
  }

  toast.warning(done, { description: problems.join(" "), duration: 15_000 });
}
