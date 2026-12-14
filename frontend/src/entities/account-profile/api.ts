import { queryOptions } from "@tanstack/react-query";
import { apiClient, type Envelope, unwrap } from "@/shared/api";
import { type AccountProfile } from "./types";

export const accountProfileApi = {
  get: async () => unwrap(await apiClient.get<Envelope<AccountProfile>>("/me/profile")),
  /**
   * Выйти. Адрес в ответе — только если человек вошёл через вход сотрудников (ADR 0039): на него надо перейти, тогда сервер входа завершит и вход сотрудников; null — переходить некуда.
   */
  logout: async (): Promise<string | null> => {
    const response =
      await apiClient.post<Envelope<{ redirectTo: string | null } | null>>("/auth/logout");
    return response.data?.result?.redirectTo ?? null;
  },
};

export const accountProfileQueries = {
  profile: () => queryOptions({ queryKey: ["account", "profile"], queryFn: accountProfileApi.get }),
};
