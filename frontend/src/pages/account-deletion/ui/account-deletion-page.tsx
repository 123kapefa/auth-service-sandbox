import { useSuspenseQuery } from "@tanstack/react-query";
import { useState } from "react";
import { accountDeletionQueries } from "@/entities/account-deletion";
import { RequestDeletionDialog, useCancelAccountDeletion } from "@/features/account-deletion";
import { formatDateTime } from "@/shared/lib/format";
import { Button, Card, CardTitle } from "@/shared/ui";

/**
 * Удаление аккаунта: что будет удалено, сколько ждём, можно ли отменить. Запрос — кнопка с подтверждением вводом слова; пока ждём,
 * аккаунт работает как обычно и показывается «удаление запланировано на …» с кнопкой отмены. Если к сроку человек оказался
 * единственным администратором приложения — удаление остановлено, об этом сказано здесь.
 */
export function AccountDeletionPage() {
  const { data: state } = useSuspenseQuery(accountDeletionQueries.state());
  const cancel = useCancelAccountDeletion();
  const [asking, setAsking] = useState(false);

  return (
    <div className="space-y-6">
      <h1 className="text-3xl font-bold tracking-tight">Удаление аккаунта</h1>

      {state.status === "pending" && (
        <Card aria-label="Удаление запланировано">
          <CardTitle>Удаление запланировано</CardTitle>
          <p className="mb-1 text-sm">
            Аккаунт будет удалён{" "}
            <strong className="font-semibold">{formatDateTime(state.scheduledAt)}</strong>. До этого
            времени он работает как обычно.
          </p>
          <p className="mb-4 text-sm text-muted-foreground">
            Передумали — отмените удаление, и ничего не изменится.
          </p>
          <Button variant="outline" disabled={cancel.isPending} onClick={() => cancel.mutate()}>
            Отменить удаление
          </Button>
        </Card>
      )}

      {state.status === "blocked" && (
        <Card aria-label="Удаление остановлено" className="border-dashed bg-hatch">
          <CardTitle>Удаление остановлено</CardTitle>
          <p className="mb-1 text-sm">
            Срок вышел, но аккаунт не удалён: вы единственный администратор{" "}
            {state.blockedApps.length === 1 ? "приложения" : "приложений"}{" "}
            <strong className="font-semibold">{state.blockedApps.join(", ")}</strong>.
          </p>
          <p className="text-sm text-muted-foreground">
            Передайте права администратора другому человеку и запросите удаление снова.
          </p>
        </Card>
      )}

      <Card aria-label="Что будет удалено">
        <CardTitle>Что произойдёт</CardTitle>
        <ul className="mb-4 list-disc space-y-1.5 pl-5 text-sm">
          <li>
            Аккаунт, пароль, ключи доступа и согласие на обработку данных будут удалены без
            возможности восстановления.
          </li>
          <li>Вы выйдете со всех устройств, а список устройств и входов будет очищен.</li>
          <li>Приглашения на ваш номер и почту перестанут действовать.</li>
          <li>
            В журнале действий останется запись об удалении только с идентификатором — без номера и
            почты.
          </li>
          <li>
            Сервисы проекта, подключённые к сервису входа, получат сообщение об удалении аккаунта и
            смогут удалить ваши данные у себя.
          </li>
        </ul>
        <p className="mb-4 text-sm text-muted-foreground">
          Аккаунт удаляется не сразу, а через {state.graceDays} дн. после запроса. Всё это время он
          работает, и удаление можно отменить в любой момент.
        </p>
        {state.status !== "pending" && (
          <Button variant="destructive" onClick={() => setAsking(true)}>
            Удалить аккаунт
          </Button>
        )}
      </Card>

      {asking && (
        <RequestDeletionDialog graceDays={state.graceDays} onClose={() => setAsking(false)} />
      )}
    </div>
  );
}
