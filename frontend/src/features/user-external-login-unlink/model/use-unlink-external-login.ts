import { useMutation, useQueryClient } from "@tanstack/react-query";
import { userApi, userQueries } from "@/entities/user";
import { notifyDone, notifyError } from "@/shared/lib/notify";

/** Отвязать внешний вход за человека (DELETE /auth/admin/users/{id}/external-logins/{provider}): после недавнего входа; сессии человека завершаются. */
export function useUnlinkExternalLogin(userId: string, onDone: () => void) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (provider: string) => userApi.unlinkExternalLogin(userId, provider),
    onSuccess: async (methods) => {
      queryClient.setQueryData(userQueries.signInMethods(userId).queryKey, methods);
      await queryClient.invalidateQueries({ queryKey: userQueries.sessions(userId).queryKey });
      notifyDone("Внешний вход отвязан, сессии человека завершены");
      onDone();
    },
    onError: (error) => notifyError("отвязка внешнего входа", error),
  });
}
