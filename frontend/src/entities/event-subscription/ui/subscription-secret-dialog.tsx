import { useState } from "react";
import { notifyError } from "@/shared/lib/notify";
import { Button, Dialog } from "@/shared/ui";
import { type IssuedSubscription } from "../types";

/**
 * Ключ подписи после создания или перевыпуска. Он больше нигде не показывается — его надо сразу положить в настройки
 * получателя (им проверяется подпись каждого события). Потерян — перевыпустить. Окно закрывается только кнопкой
 * «Я сохранил ключ» (не кликом по фону и не Esc).
 */
export function SubscriptionSecretDialog({
  issued,
  onClose,
}: {
  issued: IssuedSubscription | null;
  onClose: () => void;
}) {
  const [copied, setCopied] = useState(false);
  if (!issued) {
    return null;
  }

  const copy = async () => {
    try {
      // Буфер обмена — только в безопасном контексте (https или localhost) и с разрешения браузера.
      await navigator.clipboard.writeText(issued.secret);
      setCopied(true);
    } catch (error) {
      notifyError("скопировать ключ — выделите его и скопируйте вручную", error);
    }
  };

  const close = () => {
    setCopied(false);
    onClose();
  };

  return (
    <Dialog
      open
      dismissible={false}
      onOpenChange={(open) => !open && close()}
      title={`Ключ подписи «${issued.subscription.name}»`}
      description="Ключ показывается один раз: сохраните его в настройки получателя событий. Потерян — перевыпустите."
    >
      <dl className="grid gap-3 text-sm">
        <div>
          <dt className="text-muted-foreground">Версия ключа</dt>
          <dd className="font-mono">{issued.subscription.secretVersion}</dd>
        </div>
        <div>
          <dt className="text-muted-foreground">Ключ подписи</dt>
          <dd
            className="border border-dashed border-primary bg-hatch p-2 font-mono break-all"
            data-testid="subscription-secret"
          >
            {issued.secret}
          </dd>
        </div>
      </dl>
      <div className="mt-4 flex justify-end gap-2">
        <Button variant="outline" onClick={() => void copy()}>
          {copied ? "Скопировано" : "Скопировать ключ"}
        </Button>
        <Button onClick={close}>Я сохранил ключ</Button>
      </div>
    </Dialog>
  );
}
