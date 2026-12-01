import { queryOptions } from "@tanstack/react-query";
import { apiClient, type Envelope, unwrap } from "@/shared/api";
import { type AccountDeletion } from "./types";

export const accountDeletionApi = {
  get: async () => unwrap(await apiClient.get<Envelope<AccountDeletion>>("/me/account-deletion")),
  /** Запросить удаление; только после недавнего входа (иначе auth.reauthentication_required), единственному админу приложения — account_deletion.last_admin. */
  request: async () =>
    unwrap(
      await apiClient.post<Envelope<AccountDeletion>>("/me/account-deletion", { confirmed: true }),
    ),
  /** Отменить удаление до срока. */
  cancel: async () =>
    unwrap(await apiClient.delete<Envelope<AccountDeletion>>("/me/account-deletion")),
};

export const accountDeletionQueries = {
  state: () => queryOptions({ queryKey: ["account", "deletion"], queryFn: accountDeletionApi.get }),
};
