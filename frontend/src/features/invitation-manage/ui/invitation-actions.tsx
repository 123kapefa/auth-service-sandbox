import { useState } from "react";
import {
  canResend,
  canRevoke,
  InvitationLinkDialog,
  type Invitation,
  type IssuedInvitation,
} from "@/entities/invitation";
import { Button, ConfirmDialog } from "@/shared/ui";
import { useResendInvitation, useRevokeInvitation } from "../model/use-invitation-actions";

/** «Отправить заново» (новая ссылка, прежняя не работает) и «Отозвать» (ссылка перестаёт работать сразу). */
export function InvitationActions({ invitation }: { invitation: Invitation }) {
  const [confirm, setConfirm] = useState(false);
  const [issued, setIssued] = useState<IssuedInvitation | null>(null);
  const resend = useResendInvitation(invitation.clientId);
  const revoke = useRevokeInvitation(invitation.clientId);

  return (
    <span className="flex justify-end gap-1">
      {canResend(invitation.status) && (
        <Button
          size="sm"
          variant="ghost"
          disabled={resend.isPending}
          onClick={() =>
            resend.mutate(invitation.id, {
              onSuccess: (result) => {
                setIssued(result);
                resend.reset(); // ссылка — только в окне, не в состоянии мутации
              },
            })
          }
        >
          Отправить заново
        </Button>
      )}
      {canRevoke(invitation.status) && (
        <Button size="sm" variant="ghost" onClick={() => setConfirm(true)}>
          Отозвать
        </Button>
      )}
      <ConfirmDialog
        open={confirm}
        onOpenChange={setConfirm}
        title="Отозвать приглашение?"
        description="Ссылка перестанет работать сразу. Если человек уже открыл её, но не вошёл, роли он не получит."
        confirmLabel="Отозвать"
        destructive
        pending={revoke.isPending}
        onConfirm={() => revoke.mutate(invitation.id, { onSuccess: () => setConfirm(false) })}
      />
      <InvitationLinkDialog issued={issued} onClose={() => setIssued(null)} />
    </span>
  );
}
