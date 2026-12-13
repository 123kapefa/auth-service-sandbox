import { queryOptions } from "@tanstack/react-query";
import { apiClient, type Envelope, EnvelopeError, unwrap } from "@/shared/api";
import { type InstallationProjects } from "./types";

export const projectListApi = {
  /**
   * Проекты установки. 404 — это обычный проект, а не вход сотрудников: списка нет, и это не ошибка (null).
   * Остальные ошибки — как есть.
   */
  list: async (): Promise<InstallationProjects | null> => {
    try {
      return unwrap(await apiClient.get<Envelope<InstallationProjects>>("/auth/projects"));
    } catch (error) {
      if (error instanceof EnvelopeError && error.status === 404) {
        return null;
      }
      throw error;
    }
  },
};

export const projectListQueries = {
  list: () => queryOptions({ queryKey: ["admin", "projects"], queryFn: projectListApi.list }),
};
