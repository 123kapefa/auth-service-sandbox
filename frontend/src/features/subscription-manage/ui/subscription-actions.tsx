import { useState } from "react";
import {
  type EventSubscription,
  type IssuedSubscription,
  SubscriptionSecretDialog,
} from "@/entities/event-subscription";
import { Button, ConfirmDialog } from "@/shared/ui";
import {
  useRemoveSubscription,
  useRotateSubscriptionSecret,
  useToggleSubscription,
} from "../model/use-subscription-actions";

/** Действия с подпиской: включить/выключить, перевыпустить ключ подписи (старый сразу перестаёт подходить), удалить. */
export function SubscriptionActions({ subscription }: { subscription: EventSubscription }) {
  const [dialog, setDialog] = useState<"rotate" | "remove" | null>(null);
  const [issued, setIssued] = useState<IssuedSubscription | null>(null);
  const toggle = useToggleSubscription();
  const rotate = useRotateSubscriptionSecret();
  const remove = useRemoveSubscription();

  return (
    <span className="flex flex-wrap gap-1">
      <Button
        size="sm"
        variant="ghost"
        disabled={toggle.isPending}
        onClick={() => toggle.mutate(subscription)}
      >
        {subscription.enabled ? "Выключить" : "Включить"}
      </Button>
      <Button size="sm" variant="ghost" onClick={() => setDialog("rotate")}>
        Перевыпустить ключ
      </Button>
      <Button size="sm" variant="ghost" onClick={() => setDialog("remove")}>
        Удалить
      </Button>

      <ConfirmDialog
        open={dialog === "rotate"}
        onOpenChange={(open) => !open && setDialog(null)}
        title={`Перевыпустить ключ подписки «${subscription.name}»?`}
        description="Старый ключ сразу перестанет подходить: события в очереди подпишутся новым. Новый ключ нужно сразу положить в настройки получателя."
        confirmLabel="Перевыпустить"
        destructive
        pending={rotate.isPending}
        onConfirm={() =>
          rotate.mutate(subscription.id, {
            onSuccess: (result) => {
              setDialog(null);
              setIssued(result);
              rotate.reset(); // ключ — только в окне, не в состоянии мутации
            },
          })
        }
      />
      <ConfirmDialog
        open={dialog === "remove"}
        onOpenChange={(open) => !open && setDialog(null)}
        title={`Удалить подписку «${subscription.name}»?`}
        description="События, которые ещё ждут отправки, получатель не получит."
        confirmLabel="Удалить"
        destructive
        pending={remove.isPending}
        onConfirm={() => remove.mutate(subscription.id, { onSuccess: () => setDialog(null) })}
      />
      <SubscriptionSecretDialog issued={issued} onClose={() => setIssued(null)} />
    </span>
  );
}
