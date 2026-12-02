import { useMutation, useQueryClient } from "@tanstack/react-query";
import { userApi, userQueries } from "@/entities/user";
import { notifyError, notifySupportOutcome } from "@/shared/lib/notify";

/** Сменить номер за человека (PUT /auth/admin/users/{id}/phone): после недавнего входа; сессии человека завершаются, итог письма и сессий показывается в уведомлении. */
export function useChangePhone(userId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (phone: string) => userApi.changePhone(userId, phone),
    onSuccess: async (result) => {
      await queryClient.invalidateQueries({ queryKey: userQueries.all() });
      notifySupportOutcome("Номер изменён", result, {
        noEmail: "Письмо человеку не отправлено: нет подтверждённой почты.",
        failed: "Письмо человеку не отправлено: не удалось отправить.",
      });
    },
    onError: (error) => notifyError("смена номера", error),
  });
}
