import { useState } from "react";
import { type ExternalLoginProvider, providerLabel } from "@/entities/external-login";
import { notifyDone } from "@/shared/lib/notify";
import { Button, ConfirmDialog } from "@/shared/ui";
import { useSaveExternalLogin } from "../model/use-save-external-login";

/**
 * Включить и выключить вход через провайдера. Включить можно только настроенный (Client ID и секрет заданы). Выключение — через окно «Выключить …?»:
 * у людей, которые входят только так, входа не станет; привязки людей не удаляются, включите вход — всё вернётся.
 */
export function ToggleExternalLoginButton({ provider }: { provider: ExternalLoginProvider }) {
  const [confirming, setConfirming] = useState(false);
  const mutation = useSaveExternalLogin(provider.alias);
  const label = providerLabel(provider.alias);
  const ready = provider.configured && provider.secretSet && Boolean(provider.clientId);
  const hintId = `toggle-${provider.alias}-hint`;

  const set = (enabled: boolean) =>
    mutation.mutate(
      { enabled },
      {
        onSuccess: () => {
          setConfirming(false);
          notifyDone(enabled ? `Вход через ${label} включён` : `Вход через ${label} выключен`);
        },
      },
    );

  if (!provider.enabled) {
    return (
      <>
        <Button
          size="sm"
          disabled={!ready || mutation.isPending}
          aria-describedby={ready ? undefined : hintId}
          onClick={() => set(true)}
        >
          Включить
        </Button>
        {ready ? null : (
          <span id={hintId} className="sr-only">
            Сначала задайте Client ID и секрет
          </span>
        )}
      </>
    );
  }

  return (
    <>
      <Button
        size="sm"
        variant="outline"
        disabled={mutation.isPending}
        onClick={() => setConfirming(true)}
      >
        Выключить
      </Button>
      <ConfirmDialog
        open={confirming}
        onOpenChange={(open) => !mutation.isPending && setConfirming(open)}
        title={`Выключить вход через ${label}?`}
        description="Кнопка пропадёт с экрана входа. Люди, у которых нет пароля или кода, не смогут войти. Привязки не удаляются: после включения всё вернётся."
        confirmLabel="Выключить"
        destructive
        pending={mutation.isPending}
        onConfirm={() => set(false)}
      />
    </>
  );
}
