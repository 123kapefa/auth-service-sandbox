/** pending — ожидает, accepted — принято, revoked — отозвано, expired — просрочено. */
export type InvitationStatus = "pending" | "accepted" | "revoked" | "expired";

export type InvitationChannel = "email" | "phone";

/** Приглашение сотрудника (GET /auth/admin/apps/{clientId}/invitations). Токена ссылки здесь нет. */
export interface Invitation {
  id: string;
  clientId: string;
  roles: string[];
  channel: InvitationChannel;
  /** Почта (в нижнем регистре) или номер из одних цифр. */
  address: string;
  status: InvitationStatus;
  createdAt: string;
  expiresAt: string;
  invitedBy: string | null;
  invitedByName: string | null;
  acceptedAt: string | null;
}

/**
 * Приглашение создано или ссылка обновлена. Ссылка — только в этом ответе (в базе хеш токена): сервис её не рассылает
 * (delivery = manual) — администратор передаёт сам.
 */
export interface IssuedInvitation {
  invitation: Invitation;
  link: string;
  delivery: "manual";
}

export interface InvitationDraft {
  channel: InvitationChannel;
  address: string;
  roles: string[];
  /** Дней до конца срока (1–30); не указан — по умолчанию сервиса (7). */
  expiresInDays?: number;
}

/** Роль, в которую можно пригласить (GET …/invitations/roles). */
export interface InvitationRole {
  name: string;
  description: string | null;
}
