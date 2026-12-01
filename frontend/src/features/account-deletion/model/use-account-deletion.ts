import { useMutation, useQueryClient } from "@tanstack/react-query";
import { accountDeletionApi, accountDeletionQueries } from "@/entities/account-deletion";
import { formatDateTime } from "@/shared/lib/format";
import { notifyDone, notifyError } from "@/shared/lib/notify";

/**
 * Запросить удаление аккаунта. Вход был давно — уведомление с «Войти заново» (notifyError): после входа человек
 * нажимает ещё раз. Единственному админу приложения сервер отвечает account_deletion.last_admin с названием приложения.
 */
export function useRequestAccountDeletion(onDone?: () => void) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: accountDeletionApi.request,
    onSuccess: (state) => {
      queryClient.setQueryData(accountDeletionQueries.state().queryKey, state);
      notifyDone(`Удаление запланировано на ${formatDateTime(state.scheduledAt)}`);
      onDone?.();
    },
    onError: (error) => {
      notifyError("запросить удаление аккаунта", error);
      onDone?.();
    },
  });
}

/** Отменить удаление: аккаунт остаётся. */
export function useCancelAccountDeletion() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: accountDeletionApi.cancel,
    onSuccess: (state) => {
      queryClient.setQueryData(accountDeletionQueries.state().queryKey, state);
      notifyDone("Удаление отменено");
    },
    onError: (error) => notifyError("отменить удаление", error),
  });
}
