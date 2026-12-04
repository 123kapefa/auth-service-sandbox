import { queryOptions } from "@tanstack/react-query";
import { apiClient, type Envelope, unwrap } from "@/shared/api";
import { type PwnedPasswordSettings } from "./types";

const PATH = "/auth/admin/pwned-password-settings";

export const pwnedPasswordSettingsApi = {
  get: async () => unwrap(await apiClient.get<Envelope<PwnedPasswordSettings>>(PATH)),
  save: async (enabled: boolean) =>
    unwrap(await apiClient.put<Envelope<PwnedPasswordSettings>>(PATH, { enabled })),
};

export const pwnedPasswordSettingsQueries = {
  all: () => ["pwned-password-settings"] as const,
  settings: () =>
    queryOptions({
      queryKey: [...pwnedPasswordSettingsQueries.all(), "settings"],
      queryFn: pwnedPasswordSettingsApi.get,
    }),
};
