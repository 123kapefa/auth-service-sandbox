import { zodResolver } from "@hookform/resolvers/zod";
import { useMemo, useState } from "react";
import { useForm, useWatch } from "react-hook-form";
import { type ExternalLoginProvider } from "@/entities/external-login";
import { notifyDone } from "@/shared/lib/notify";
import { Button, Dialog, FieldError, Input, Label } from "@/shared/ui";
import { ENVIRONMENTS, type EsiaForm, esiaSchema } from "../model/esia-schema";
import { useSaveEsia } from "../model/use-save-esia";

/** Хост адреса (в нижнем регистре, без хвостовой точки) — для предупреждения о смене хоста; пусто — адрес не разобрать. */
function hostOf(value: string): string {
  try {
    return new URL(value.trim()).hostname.toLowerCase().replace(/\.+$/, "");
  } catch {
    return "";
  }
}

const formOf = (provider: ExternalLoginProvider): EsiaForm => ({
  clientId: provider.clientId ?? "",
  environment: provider.environment ?? "",
  signerUrl: provider.signerUrl ?? "",
  signerToken: "",
  removeSignerToken: false,
  certificateHash: provider.certificateHash ?? "",
});

/**
 * Госуслуги: мнемоника, среда, адрес сервиса подписи, токен к нему, хэш сертификата. Токен — только на запись (password, без автозаполнения), пустое поле — «не менять»;
 * после сохранения и при закрытии окна форма и состояние запроса очищаются. Сохранённый вход выключен: включают его после проверки подключения.
 */
export function ConfigureEsiaButton({ provider }: { provider: ExternalLoginProvider }) {
  const [open, setOpen] = useState(false);
  const mutation = useSaveEsia();
  const schema = useMemo(() => esiaSchema(provider.configured), [provider.configured]);
  const form = useForm<EsiaForm>({
    resolver: zodResolver(schema),
    defaultValues: formOf(provider),
  });
  const errors = form.formState.errors;
  const [watchedUrl, watchedToken, watchedRemove] = useWatch({
    control: form.control,
    name: ["signerUrl", "signerToken", "removeSignerToken"],
  });
  const hostChangedWithoutToken =
    provider.signerTokenSet &&
    !watchedToken &&
    !watchedRemove &&
    hostOf(watchedUrl) !== "" &&
    hostOf(watchedUrl) !== hostOf(provider.signerUrl ?? "");

  const reset = () => form.reset(formOf(provider));
  const close = () => {
    if (mutation.isPending) {
      return; // пока запрос идёт, окно не закрываем: иначе пропадёт и уведомление об успехе
    }

    setOpen(false);
    reset();
    mutation.reset();
  };
  const show = () => {
    reset();
    setOpen(true);
  };

  const submit = form.handleSubmit((values) =>
    mutation.mutate(
      {
        clientId: values.clientId.trim() || undefined,
        environment: values.environment || undefined,
        signerUrl: values.signerUrl.trim() || undefined,
        signerToken: values.signerToken || undefined,
        removeSignerToken: values.removeSignerToken || undefined,
        certificateHash: values.certificateHash.trim() || undefined,
      },
      {
        onSuccess: (saved) => {
          setOpen(false);
          form.reset(formOf(saved));
          mutation.reset();
          notifyDone("Настройки сохранены");
        },
      },
    ),
  );

  return (
    <>
      <Button size="sm" variant="outline" onClick={show}>
        {provider.configured ? "Изменить" : "Настроить"}
      </Button>
      <Dialog
        open={open}
        onOpenChange={(next) => (next ? show() : close())}
        eyebrow="Внешний вход"
        title="Госуслуги"
        description="Данные вашей информационной системы в ЕСИА. После сохранения пройдите проверку подключения — тогда вход можно включить."
      >
        <form onSubmit={submit} className="grid gap-3" noValidate autoComplete="off">
          <div className="grid gap-1">
            <Label htmlFor="esia-client-id">Мнемоника системы</Label>
            <Input
              id="esia-client-id"
              autoComplete="off"
              spellCheck={false}
              aria-invalid={errors.clientId ? true : undefined}
              aria-describedby="esia-client-id-error"
              {...form.register("clientId")}
            />
            <FieldError id="esia-client-id-error" message={errors.clientId?.message} />
          </div>
          <div className="grid gap-1">
            <Label htmlFor="esia-environment">Среда ЕСИА</Label>
            <select
              id="esia-environment"
              className="h-10 w-full border border-border bg-background px-3 text-sm"
              aria-invalid={errors.environment ? true : undefined}
              aria-describedby="esia-environment-error"
              {...form.register("environment")}
            >
              <option value="">— выберите —</option>
              {ENVIRONMENTS.map((environment) => (
                <option key={environment.value} value={environment.value}>
                  {environment.label}
                </option>
              ))}
            </select>
            <FieldError id="esia-environment-error" message={errors.environment?.message} />
          </div>
          <div className="grid gap-1">
            <Label htmlFor="esia-signer-url">Адрес сервиса подписи</Label>
            <Input
              id="esia-signer-url"
              autoComplete="off"
              spellCheck={false}
              placeholder="https://signer.example.com/sign"
              aria-invalid={errors.signerUrl ? true : undefined}
              aria-describedby="esia-signer-url-error"
              {...form.register("signerUrl")}
            />
            <p className="text-xs text-muted-foreground">
              Сервис компании с КриптоПро или аналогом: принимает текст, отдаёт подпись по ГОСТ.
              Сервер входа ходит по этому адресу сам.
            </p>
            <FieldError id="esia-signer-url-error" message={errors.signerUrl?.message} />
            {hostChangedWithoutToken ? (
              <p role="status" className="text-xs">
                Адрес на другом хосте: прежний токен к нему не пойдёт. Задайте токен для нового
                сервиса или отметьте «Удалить прежний токен».
              </p>
            ) : null}
          </div>
          <div className="grid gap-1">
            <Label htmlFor="esia-signer-token">Токен сервиса подписи</Label>
            <Input
              id="esia-signer-token"
              type="password"
              autoComplete="new-password"
              spellCheck={false}
              data-1p-ignore
              data-lpignore="true"
              data-form-type="other"
              placeholder={
                provider.signerTokenSet ? "оставьте пустым, чтобы не менять" : "необязательно"
              }
              aria-invalid={errors.signerToken ? true : undefined}
              aria-describedby="esia-signer-token-error"
              {...form.register("signerToken")}
            />
            <p className="text-xs text-muted-foreground">
              Не короче 16 знаков, без пробелов. Без токена подпись может получить любой, кто
              достанет сервис. При смене адреса на другой хост задайте токен заново или удалите
              прежний.
            </p>
            <FieldError id="esia-signer-token-error" message={errors.signerToken?.message} />
            {provider.signerTokenSet ? (
              <label className="flex items-center gap-2 text-sm">
                <input
                  type="checkbox"
                  aria-describedby="esia-remove-token-error"
                  {...form.register("removeSignerToken")}
                />
                Удалить прежний токен
              </label>
            ) : null}
            <FieldError id="esia-remove-token-error" message={errors.removeSignerToken?.message} />
          </div>
          <div className="grid gap-1">
            <Label htmlFor="esia-hash">Хэш сертификата (client_certificate_hash)</Label>
            <Input
              id="esia-hash"
              autoComplete="off"
              spellCheck={false}
              className="font-mono"
              aria-invalid={errors.certificateHash ? true : undefined}
              aria-describedby="esia-hash-error"
              {...form.register("certificateHash")}
            />
            <p className="text-xs text-muted-foreground">
              Хэш сертификата системы по ГОСТ Р 34.11-2012: 64 или 128 шестнадцатеричных знаков.
            </p>
            <FieldError id="esia-hash-error" message={errors.certificateHash?.message} />
          </div>
          <div className="flex justify-end gap-2">
            <Button type="button" variant="outline" disabled={mutation.isPending} onClick={close}>
              Отмена
            </Button>
            <Button type="submit" disabled={mutation.isPending}>
              Сохранить
            </Button>
          </div>
        </form>
      </Dialog>
    </>
  );
}
