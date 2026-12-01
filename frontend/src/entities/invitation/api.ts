import { queryOptions } from "@tanstack/react-query";
import { apiClient, type Envelope, unwrap } from "@/shared/api";
import {
  type Invitation,
  type InvitationDraft,
  type InvitationRole,
  type IssuedInvitation,
} from "./types";

const base = (clientId: string) => `/auth/admin/apps/${clientId}/invitations`;

export const invitationApi = {
  list: async (clientId: string) =>
    unwrap(await apiClient.get<Envelope<Invitation[]>>(base(clientId))),
  roles: async (clientId: string) =>
    unwrap(await apiClient.get<Envelope<InvitationRole[]>>(`${base(clientId)}/roles`)),
  create: async (clientId: string, draft: InvitationDraft) =>
    unwrap(await apiClient.post<Envelope<IssuedInvitation>>(base(clientId), draft)),
  /** Новая ссылка: прежняя перестаёт работать, срок отсчитывается заново. */
  resend: async (clientId: string, id: string) =>
    unwrap(await apiClient.post<Envelope<IssuedInvitation>>(`${base(clientId)}/${id}/resend`)),
  /** Ссылка перестаёт работать сразу. */
  revoke: async (clientId: string, id: string) =>
    unwrap(await apiClient.post<Envelope<Invitation>>(`${base(clientId)}/${id}/revoke`)),
};

export const invitationQueries = {
  all: (clientId: string) => ["apps", clientId, "invitations"] as const,
  list: (clientId: string) =>
    queryOptions({
      queryKey: [...invitationQueries.all(clientId), "list"],
      queryFn: () => invitationApi.list(clientId),
    }),
  roles: (clientId: string) =>
    queryOptions({
      queryKey: [...invitationQueries.all(clientId), "roles"],
      queryFn: () => invitationApi.roles(clientId),
    }),
};
