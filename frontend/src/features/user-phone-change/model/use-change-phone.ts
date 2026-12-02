import { useMutation, useQueryClient } from "@tanstack/react-query";
import { userApi, userQueries } from "@/entities/user";
import { notifyDone, notifyError } from "@/shared/lib/notify";

/** Сменить номер за человека (PUT /auth/admin/users/{id}/phone): после недавнего входа; сессии человека завершаются. */
export function useChangePhone(userId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (phone: string) => userApi.changePhone(userId, phone),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: userQueries.all() });
      notifyDone("Номер изменён, сессии человека завершены");
    },
    onError: (error) => notifyError("смена номера", error),
  });
}
