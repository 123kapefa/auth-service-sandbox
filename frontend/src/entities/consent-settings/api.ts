import { queryOptions } from "@tanstack/react-query";
import { apiClient, type Envelope, unwrap } from "@/shared/api";
import { type ConsentSettings, type ConsentSettingsChanges } from "./types";

export const consentSettingsApi = {
  get: async () =>
    unwrap(await apiClient.get<Envelope<ConsentSettings>>("/auth/admin/consent-settings")),
  save: async (changes: ConsentSettingsChanges) =>
    unwrap(await apiClient.put<Envelope<ConsentSettings>>("/auth/admin/consent-settings", changes)),
};

export const consentSettingsQueries = {
  all: () => ["consent-settings"] as const,
  settings: () =>
    queryOptions({
      queryKey: [...consentSettingsQueries.all(), "settings"],
      queryFn: consentSettingsApi.get,
    }),
};
