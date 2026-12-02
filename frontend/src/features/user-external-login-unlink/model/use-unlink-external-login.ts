import { useMutation, useQueryClient } from "@tanstack/react-query";
import { userApi, userQueries } from "@/entities/user";
import { notifyError, notifySupportOutcome } from "@/shared/lib/notify";

/** Отвязать внешний вход за человека (DELETE /auth/admin/users/{id}/external-logins/{provider}): после недавнего входа; сессии человека завершаются. */
export function useUnlinkExternalLogin(userId: string, onDone: () => void) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (provider: string) => userApi.unlinkExternalLogin(userId, provider),
    onSuccess: async (result) => {
      queryClient.setQueryData(userQueries.signInMethods(userId).queryKey, result.methods);
      await queryClient.invalidateQueries({ queryKey: userQueries.sessions(userId).queryKey });
      notifySupportOutcome("Внешний вход отвязан", result, {
        noEmail: "Человеку не сообщили: нет ни подтверждённой почты, ни номера.",
        failed: "Человеку не сообщили: уведомление не удалось отправить.",
      });
      onDone();
    },
    onError: (error) => notifyError("отвязка внешнего входа", error),
  });
}
