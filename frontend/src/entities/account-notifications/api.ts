import { queryOptions } from "@tanstack/react-query";
import { apiClient, type Envelope, unwrap } from "@/shared/api";
import { type NotificationSettings } from "./types";

export const accountNotificationsApi = {
  get: async () => unwrap(await apiClient.get<Envelope<NotificationSettings>>("/me/notifications")),
  /** Включить или выключить уведомление о новом устройстве; выключить — только после недавнего входа (auth.reauthentication_required). */
  setNewDevice: async (newDevice: boolean) =>
    unwrap(await apiClient.put<Envelope<NotificationSettings>>("/me/notifications", { newDevice })),
};

export const accountNotificationsQueries = {
  settings: () =>
    queryOptions({
      queryKey: ["account", "notifications"],
      queryFn: accountNotificationsApi.get,
    }),
};
