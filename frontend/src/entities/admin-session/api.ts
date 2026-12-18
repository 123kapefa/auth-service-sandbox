import { queryOptions } from "@tanstack/react-query";
import { apiClient, type Envelope, unwrap } from "@/shared/api";
import { ADMIN_BASE } from "@/shared/config/routes";
import { type AdminSession } from "./types";

export const adminSessionApi = {
  me: async () => unwrap(await apiClient.get<Envelope<AdminSession>>("/auth/admin/me")),
  /**
   * Выйти. Адрес в ответе — только при входе в админку через вход сотрудников: на него надо перейти, тогда сервер входа завершит и вход сотрудников;
   * null — переходить некуда (сессия уже завершена). После выхода сервер входа возвращает в админку (return_to): оттуда следующий вход идёт через вход
   * сотрудников, а не через публичную страницу проекта (8а репетиции 20.12).
   */
  logout: async (): Promise<string | null> => {
    const response = await apiClient.post<Envelope<{ redirectTo: string | null } | null>>(
      `/auth/logout?return_to=${encodeURIComponent(`${ADMIN_BASE}/`)}`,
    );
    return response.data?.result?.redirectTo ?? null;
  },
  /** Режимы, между которыми можно переключиться (GET /me/): у сотрудника с ролью покупателя — и customer. */
  modes: async () =>
    unwrap(await apiClient.get<Envelope<{ availableModes: string[] }>>("/me/")).availableModes,
  /** Сменить активный режим: новые токены сервис сразу кладёт в cookie. */
  switchMode: async (activeMode: string) => {
    unwrap(await apiClient.post<Envelope<unknown>>("/auth/mode", { activeMode }));
  },
};

export const adminSessionQueries = {
  me: () => queryOptions({ queryKey: ["admin", "me"], queryFn: adminSessionApi.me }),
  modes: () => queryOptions({ queryKey: ["admin", "modes"], queryFn: adminSessionApi.modes }),
};
