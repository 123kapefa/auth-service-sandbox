import { queryOptions } from "@tanstack/react-query";
import { apiClient, type Envelope, unwrap } from "@/shared/api";
import { type PhoneSettings } from "./types";

const PATH = "/auth/admin/phone-settings";

export const phoneSettingsApi = {
  get: async () => unwrap(await apiClient.get<Envelope<PhoneSettings>>(PATH)),
  save: async (defaultCountry: string) =>
    unwrap(await apiClient.put<Envelope<PhoneSettings>>(PATH, { defaultCountry })),
};

export const phoneSettingsQueries = {
  all: () => ["phone-settings"] as const,
  settings: () =>
    queryOptions({
      queryKey: [...phoneSettingsQueries.all(), "settings"],
      queryFn: phoneSettingsApi.get,
    }),
};
