import { queryOptions } from "@tanstack/react-query";
import { apiClient, type Envelope, unwrap } from "@/shared/api";
import { type RetentionPolicy } from "./types";

export const retentionApi = {
  get: async () => unwrap(await apiClient.get<Envelope<RetentionPolicy>>("/auth/admin/retention")),
};

export const retentionQueries = {
  all: () => ["retention"] as const,
  policy: () =>
    queryOptions({
      queryKey: [...retentionQueries.all(), "policy"],
      queryFn: retentionApi.get,
    }),
};
