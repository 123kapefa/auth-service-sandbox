import { useState } from "react";
import { formatDateTime } from "@/shared/lib/format";
import { notifyError } from "@/shared/lib/notify";
import { Button, Dialog } from "@/shared/ui";
import { formatInvitationAddress } from "../model";
import { type IssuedInvitation } from "../types";

/**
 * Ссылка приглашения после создания или «Отправить заново». Показывается один раз: в базе только хеш токена, восстановить ссылку нельзя —
 * потерянную заменяет «Отправить заново». Сервис письма и SMS по произвольному адресу не рассылает, поэтому администратор передаёт ссылку сам.
 * Окно закрывается только кнопкой, как окно с секретом ключа.
 */
export function InvitationLinkDialog({
  issued,
  onClose,
}: {
  issued: IssuedInvitation | null;
  onClose: () => void;
}) {
  const [copied, setCopied] = useState(false);
  if (!issued) {
    return null;
  }

  const copy = async () => {
    try {
      await navigator.clipboard.writeText(issued.link);
      setCopied(true);
    } catch (error) {
      notifyError("скопировать ссылку — выделите её и скопируйте вручную", error);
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
      onOpenChange={(open) => {
        if (!open) {
          close();
        }
      }}
      title="Ссылка-приглашение"
      description="Ссылка показывается один раз. Сервис её не рассылает — передайте человеку сами (почта, мессенджер). Потеряли — отправьте заново."
    >
      <dl className="grid gap-3 text-sm">
        <div>
          <dt className="text-muted-foreground">Кому</dt>
          <dd className="font-mono">{formatInvitationAddress(issued.invitation)}</dd>
        </div>
        <div>
          <dt className="text-muted-foreground">Роли</dt>
          <dd>{issued.invitation.roles.join(", ")}</dd>
        </div>
        <div>
          <dt className="text-muted-foreground">Действует до</dt>
          <dd>{formatDateTime(issued.invitation.expiresAt)}</dd>
        </div>
        <div>
          <dt className="text-muted-foreground">Ссылка</dt>
          <dd
            className="border border-dashed border-primary bg-hatch p-2 font-mono break-all"
            data-testid="invitation-link"
          >
            {issued.link}
          </dd>
        </div>
      </dl>
      <p className="mt-3 text-xs text-muted-foreground">
        Принять приглашение сможет только тот, у кого подтверждён этот адрес: пусть войдёт по ссылке
        на этот номер или почту.
      </p>
      <div className="mt-4 flex justify-end gap-2">
        <Button variant="outline" onClick={() => void copy()}>
          {copied ? "Скопировано" : "Скопировать ссылку"}
        </Button>
        <Button onClick={close}>Я передал ссылку</Button>
      </div>
    </Dialog>
  );
}
