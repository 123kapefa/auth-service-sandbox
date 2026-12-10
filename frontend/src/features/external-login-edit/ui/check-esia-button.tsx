import { useState } from "react";
import { type EsiaCheck, type ExternalLoginProvider } from "@/entities/external-login";
import { Button, Dialog } from "@/shared/ui";
import { useCheckEsia } from "../model/use-save-esia";

const STEP_TITLES: Record<string, string> = {
  signer: "Сервис подписи отвечает",
  signature: "Подпись корректна (ГОСТ)",
  certificate: "Сертификат действует, хэш совпал",
};

/**
 * Проверка подключения Госуслуг по сохранённым значениям: сервис подписи, подпись, сертификат. Она подтверждает НАШУ сторону; что ЕСИА знает мнемонику и принимает подпись,
 * показывает только настоящий вход — окно напоминает об этом.
 */
export function CheckEsiaButton({ provider }: { provider: ExternalLoginProvider }) {
  const [result, setResult] = useState<EsiaCheck | null>(null);
  const mutation = useCheckEsia();
  const ready =
    provider.configured && Boolean(provider.signerUrl) && Boolean(provider.certificateHash);

  return (
    <>
      <Button
        size="sm"
        variant="outline"
        disabled={!ready || mutation.isPending}
        onClick={() => mutation.mutate(undefined, { onSuccess: setResult })}
      >
        {mutation.isPending ? "Проверяем…" : "Проверить подключение"}
      </Button>
      <Dialog
        open={result !== null}
        onOpenChange={(open) => !open && setResult(null)}
        eyebrow="Госуслуги"
        title={result?.ok ? "Проверка пройдена" : "Проверка не пройдена"}
        description={
          result?.ok
            ? `Сервис подписи и сертификат в порядке.${provider.enabled ? "" : " Теперь вход можно включить."} Что ЕСИА принимает вашу мнемонику и подпись, покажет только настоящий вход через Госуслуги.`
            : "Исправьте настройки или сервис подписи и проверьте снова."
        }
      >
        <ul className="mb-4 grid gap-2 text-sm">
          {result?.steps.map((step) => (
            <li key={step.id} className="flex gap-2">
              <span aria-hidden>{step.status === "ok" ? "✓" : "✗"}</span>
              <span className="sr-only">{step.status === "ok" ? "Пройден:" : "Не пройден:"}</span>
              <span>
                <span className="font-medium">{STEP_TITLES[step.id] ?? step.id}</span>
                <span className="block text-xs text-muted-foreground">{step.message}</span>
              </span>
            </li>
          ))}
        </ul>
        <div className="flex justify-end">
          <Button type="button" onClick={() => setResult(null)}>
            Закрыть
          </Button>
        </div>
      </Dialog>
    </>
  );
}
