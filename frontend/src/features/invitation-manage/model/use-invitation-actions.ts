import { useMutation, useQueryClient } from "@tanstack/react-query";
import { invitationApi, invitationQueries } from "@/entities/invitation";
import { notifyDone, notifyError } from "@/shared/lib/notify";

export function useResendInvitation(clientId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => invitationApi.resend(clientId, id),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: invitationQueries.all(clientId) });
    },
    onError: (error) => notifyError("отправить приглашение заново", error),
  });
}

export function useRevokeInvitation(clientId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => invitationApi.revoke(clientId, id),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: invitationQueries.all(clientId) });
      notifyDone("Приглашение отозвано");
    },
    onError: (error) => notifyError("отозвать приглашение", error),
  });
}
