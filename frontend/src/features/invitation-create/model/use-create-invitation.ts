import { useMutation, useQueryClient } from "@tanstack/react-query";
import { invitationApi, invitationQueries, type InvitationDraft } from "@/entities/invitation";
import { notifyError } from "@/shared/lib/notify";

export function useCreateInvitation(clientId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (draft: InvitationDraft) => invitationApi.create(clientId, draft),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: invitationQueries.all(clientId) });
    },
    onError: (error) => notifyError("пригласить", error),
  });
}
