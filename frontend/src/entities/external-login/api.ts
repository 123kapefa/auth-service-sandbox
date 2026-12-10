import { queryOptions } from "@tanstack/react-query";
import { apiClient, type Envelope, unwrap } from "@/shared/api";
import {
  type EsiaCheck,
  type EsiaSave,
  type ExternalLoginProvider,
  type ExternalLoginSave,
} from "./types";

const BASE = "/auth/admin/external-login";

export const externalLoginApi = {
  list: async () => unwrap(await apiClient.get<Envelope<ExternalLoginProvider[]>>(BASE)),
  save: async (alias: string, save: ExternalLoginSave) =>
    unwrap(
      await apiClient.put<Envelope<ExternalLoginProvider>>(
        `${BASE}/${encodeURIComponent(alias)}`,
        save,
      ),
    ),
  saveEsia: async (save: EsiaSave) =>
    unwrap(await apiClient.put<Envelope<ExternalLoginProvider>>(`${BASE}/esia`, save)),
  checkEsia: async () => unwrap(await apiClient.post<Envelope<EsiaCheck>>(`${BASE}/esia/check`)),
};

export const externalLoginQueries = {
  all: () => ["external-login"] as const,
  list: () =>
    queryOptions({
      queryKey: [...externalLoginQueries.all(), "list"],
      queryFn: externalLoginApi.list,
    }),
};
