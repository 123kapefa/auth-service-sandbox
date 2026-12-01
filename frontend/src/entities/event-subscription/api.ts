import { queryOptions } from "@tanstack/react-query";
import { apiClient, type Envelope, unwrap } from "@/shared/api";
import {
  type EventSubscription,
  type EventTypeInfo,
  type IssuedSubscription,
  type SubscriptionDraft,
  type SubscriptionUpdate,
} from "./types";

const BASE = "/auth/admin/subscriptions";

export const subscriptionApi = {
  list: async () => unwrap(await apiClient.get<Envelope<EventSubscription[]>>(BASE)),
  eventTypes: async () =>
    unwrap(await apiClient.get<Envelope<EventTypeInfo[]>>(`${BASE}/event-types`)),
  create: async (draft: SubscriptionDraft) =>
    unwrap(await apiClient.post<Envelope<IssuedSubscription>>(BASE, draft)),
  update: async (id: string, update: SubscriptionUpdate) =>
    unwrap(await apiClient.put<Envelope<EventSubscription>>(`${BASE}/${id}`, update)),
  rotateSecret: async (id: string) =>
    unwrap(await apiClient.post<Envelope<IssuedSubscription>>(`${BASE}/${id}/rotate-secret`)),
  remove: async (id: string) => unwrap(await apiClient.delete<Envelope<null>>(`${BASE}/${id}`)),
};

export const subscriptionQueries = {
  all: () => ["subscriptions"] as const,
  list: () =>
    queryOptions({
      queryKey: [...subscriptionQueries.all(), "list"],
      queryFn: subscriptionApi.list,
    }),
  eventTypes: () =>
    queryOptions({
      queryKey: [...subscriptionQueries.all(), "event-types"],
      queryFn: subscriptionApi.eventTypes,
      staleTime: Infinity, // список типов меняется только с версией сервиса
    }),
};
