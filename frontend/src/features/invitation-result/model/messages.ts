const ERRORS: ReadonlyMap<string, string> = new Map([
  ["invitation.not_found", "Приглашение не найдено. Проверьте ссылку или попросите прислать новую."],
  ["invitation.expired", "Срок приглашения истёк. Попросите прислать новое."],
  ["invitation.revoked", "Приглашение отозвано. Попросите прислать новое."],
  ["invitation.already_used", "Приглашение уже принято."],
  ["invitation.user_blocked", "Учётная запись заблокирована."],
]);

const FALLBACK = "Приглашение принять не удалось. Попросите прислать новое.";

export interface InvitationNotice {
  kind: "accepted" | "error";
  /** Вошёл не тот человек: нужен выход и повторное открытие ссылки (20.3). */
  canSwitchAccount: boolean;
  text: string;
}

/**
 * Что сказать по параметрам адреса после входа по ссылке приглашения (`invitation_error` / `invitation`, ADR 0026). `who` — под кем человек
 * вошёл (телефон или почта): адрес самого приглашения не показываем — он принадлежит приглашённому, а вошёл, возможно, посторонний.
 * Текст — только из фиксированных строк, из адреса в разметку ничего не попадает.
 */
export function invitationNotice(params: URLSearchParams, who: string | null): InvitationNotice | null {
  const error = params.get("invitation_error");
  if (error === "invitation.address_mismatch") {
    return {
      kind: "error",
      canSwitchAccount: true,
      text: `Вы вошли ${who ? `как ${who}` : "под другой учётной записью"}, а приглашение отправлено на другой адрес, и роли вам не выданы. Выйдите и откройте ссылку приглашения снова.`,
    };
  }

  if (error === "invitation.address_not_confirmed") {
    return {
      kind: "error",
      canSwitchAccount: true,
      text: "Адрес приглашения не подтверждён в вашей учётной записи. Выйдите, откройте ссылку снова и войдите по коду на этот номер или почту.",
    };
  }

  if (error) {
    return { kind: "error", canSwitchAccount: false, text: ERRORS.get(error) ?? FALLBACK };
  }

  return params.get("invitation") === "accepted"
    ? { kind: "accepted", canSwitchAccount: false, text: "Приглашение принято, роли выданы." }
    : null;
}
