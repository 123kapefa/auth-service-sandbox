import { queryOptions } from "@tanstack/react-query";
import { apiClient, type Envelope, unwrap } from "@/shared/api";
import { type ProjectApp, type ProjectAppDraft } from "./types";

const BASE = "/auth/admin/apps";

export const projectAppApi = {
  list: async () => unwrap(await apiClient.get<Envelope<ProjectApp[]>>(BASE)),
  create: async (draft: ProjectAppDraft) =>
    unwrap(await apiClient.post<Envelope<ProjectApp>>(BASE, draft)),
  setWebUrls: async (code: string, webUrls: string[]) =>
    unwrap(await apiClient.put<Envelope<ProjectApp>>(`${BASE}/${code}/web`, { webUrls })),
};

export const projectAppQueries = {
  all: () => ["project-apps"] as const,
  list: () =>
    queryOptions({
      queryKey: [...projectAppQueries.all(), "list"],
      queryFn: projectAppApi.list,
    }),
};
