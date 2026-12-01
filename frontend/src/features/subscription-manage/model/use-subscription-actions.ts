import { useMutation, useQueryClient } from "@tanstack/react-query";
import {
  type EventSubscription,
  subscriptionApi,
  subscriptionQueries,
} from "@/entities/event-subscription";
import { notifyDone, notifyError } from "@/shared/lib/notify";

/** Включить или выключить подписку: выключенная ничего не получает, и события за время паузы ей не досылаются. */
export function useToggleSubscription() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (subscription: EventSubscription) =>
      subscriptionApi.update(subscription.id, {
        name: subscription.name,
        url: subscription.url,
        eventTypes: subscription.eventTypes,
        app: subscription.app,
        enabled: !subscription.enabled,
      }),
    onSuccess: async (updated) => {
      await queryClient.invalidateQueries({ queryKey: subscriptionQueries.all() });
      notifyDone(updated.enabled ? "Подписка включена" : "Подписка выключена");
    },
    onError: (error) => notifyError("изменить подписку", error),
  });
}

export function useRotateSubscriptionSecret() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => subscriptionApi.rotateSecret(id),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: subscriptionQueries.all() });
    },
    onError: (error) => notifyError("перевыпустить ключ подписки", error),
  });
}

export function useRemoveSubscription() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => subscriptionApi.remove(id),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: subscriptionQueries.all() });
      notifyDone("Подписка удалена");
    },
    onError: (error) => notifyError("удалить подписку", error),
  });
}
