import { formatPhone } from "@/shared/lib/format";
import { type Invitation, type InvitationStatus } from "./types";

export const INVITATION_STATUS_LABELS: Record<InvitationStatus, string> = {
  pending: "ожидает",
  accepted: "принято",
  revoked: "отозвано",
  expired: "просрочено",
};

/** Адрес приглашения для людей: номер — «+7 999 000-00-10», почта — как есть. */
export function formatInvitationAddress(invitation: Pick<Invitation, "channel" | "address">) {
  return invitation.channel === "phone"
    ? formatPhone(`+${invitation.address}`)
    : invitation.address;
}

/** Новую ссылку можно получить, пока приглашение не принято и не отозвано (просроченное — тоже). */
export function canResend(status: InvitationStatus): boolean {
  return status === "pending" || status === "expired";
}

export function canRevoke(status: InvitationStatus): boolean {
  return status === "pending";
}
