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
    // Не ждём обновления списка: ключ нужно показать сразу, а список подтянется сам.
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: subscriptionQueries.all() });
    },
    onError: (error) => notifyError("создать подписку", error),
  });
}
