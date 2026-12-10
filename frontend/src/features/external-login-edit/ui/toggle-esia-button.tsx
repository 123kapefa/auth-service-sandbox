import { useState } from "react";
import { type ExternalLoginProvider } from "@/entities/external-login";
import { notifyDone } from "@/shared/lib/notify";
import { Button, ConfirmDialog } from "@/shared/ui";
import { useSaveEsia } from "../model/use-save-esia";

/**
 * Включить и выключить Госуслуги. Включить выключенный вход можно после пройденной проверки подключения; без неё — «Включить без проверки» с предупреждением
 * (обход пишется в журнал). Выключение — через окно «Выключить …?»: у людей, которые входят только так, входа не станет; привязки не удаляются.
 */
export function ToggleEsiaButton({ provider }: { provider: ExternalLoginProvider }) {
  const [confirm, setConfirm] = useState<"off" | "bypass" | null>(null);
  const mutation = useSaveEsia();
  const ready =
    provider.configured &&
    Boolean(provider.signerUrl) &&
    Boolean(provider.certificateHash) &&
    Boolean(provider.clientId);
  const checked = Boolean(provider.checkedAt);

  const set = (enabled: boolean, skipCheck?: boolean) =>
    mutation.mutate(
      { enabled, skipCheck },
      {
        onSuccess: () => {
          setConfirm(null);
          notifyDone(enabled ? "Вход через Госуслуги включён" : "Вход через Госуслуги выключен");
        },
      },
    );

  if (provider.enabled) {
    return (
      <>
        <Button
          size="sm"
          variant="outline"
          disabled={mutation.isPending}
          onClick={() => setConfirm("off")}
        >
          Выключить
        </Button>
        <ConfirmDialog
          open={confirm === "off"}
          onOpenChange={(open) => !mutation.isPending && setConfirm(open ? "off" : null)}
          title="Выключить вход через Госуслуги?"
          description="Кнопка пропадёт с экрана входа. Люди, у которых нет пароля или кода, не смогут войти. Привязки не удаляются: после включения всё вернётся."
          confirmLabel="Выключить"
          destructive
          pending={mutation.isPending}
          onConfirm={() => set(false)}
        />
      </>
    );
  }

  if (checked) {
    return (
      <Button size="sm" disabled={!ready || mutation.isPending} onClick={() => set(true)}>
        Включить
      </Button>
    );
  }

  return (
    <>
      <Button
        size="sm"
        variant="outline"
        disabled={!ready || mutation.isPending}
        aria-describedby="esia-bypass-hint"
        onClick={() => setConfirm("bypass")}
      >
        Включить без проверки
      </Button>
      <span id="esia-bypass-hint" className="sr-only">
        {ready
          ? "Проверка подключения не пройдена: лучше сначала проверить"
          : "Сначала настройте Госуслуги и пройдите проверку"}
      </span>
      <ConfirmDialog
        open={confirm === "bypass"}
        onOpenChange={(open) => !mutation.isPending && setConfirm(open ? "bypass" : null)}
        title="Включить Госуслуги без проверки?"
        description="Проверка подключения не пройдена. Если сервис подписи или сертификат настроены неверно, на экране входа появится кнопка, которая ведёт на ошибку. Действие записывается в журнал."
        confirmLabel="Включить без проверки"
        destructive
        pending={mutation.isPending}
        onConfirm={() => set(true, true)}
      />
    </>
  );
}
