import { useMutation, useQueryClient } from "@tanstack/react-query";
import {
  subscriptionApi,
  subscriptionQueries,
  type SubscriptionDraft,
} from "@/entities/event-subscription";
import { notifyError } from "@/shared/lib/notify";

export function useCreateSubscription() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (draft: SubscriptionDraft) => subscriptionApi.create(draft),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: subscriptionQueries.all() });
    },
    onError: (error) => notifyError("создать подписку", error),
  });
}
