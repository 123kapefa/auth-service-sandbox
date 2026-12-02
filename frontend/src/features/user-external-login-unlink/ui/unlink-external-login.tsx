import { useState } from "react";
import { Button, ConfirmDialog } from "@/shared/ui";
import { useUnlinkExternalLogin } from "../model/use-unlink-external-login";

/**
 * «Отвязать» у привязанного внешнего входа (Яндекс ID, Госуслуги) в карточке. Правило «последний способ» — как в кабинете: если после
 * отвязки войти будет нечем, кнопка неактивна (blocked — почему), а сервер всё равно ответит отказом. Себе — нельзя (кабинет).
 */
export function UnlinkExternalLogin({
  userId,
  provider,
  title,
  blocked,
}: {
  userId: string;
  provider: string;
  title: string;
  blocked: string | null;
}) {
  const [confirm, setConfirm] = useState(false);
  const unlink = useUnlinkExternalLogin(userId, () => setConfirm(false));

  return (
    <>
      <Button
        size="sm"
        variant="outline"
        aria-label={`Отвязать ${title}`}
        disabled={blocked !== null}
        onClick={() => setConfirm(true)}
      >
        Отвязать
      </Button>
      {blocked && <span className="text-muted-foreground">{blocked}</span>}
      <ConfirmDialog
        open={confirm}
        onOpenChange={setConfirm}
        title={`Отвязать ${title}?`}
        description="Войти через этот внешний вход в аккаунт больше будет нельзя. Все сессии человека завершатся, ему придёт письмо, действие попадёт в журнал."
        confirmLabel="Отвязать"
        destructive
        pending={unlink.isPending}
        onConfirm={() => unlink.mutate(provider)}
      />
    </>
  );
}
