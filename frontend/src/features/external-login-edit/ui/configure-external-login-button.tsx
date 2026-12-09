import { zodResolver } from "@hookform/resolvers/zod";
import { useMemo, useState } from "react";
import { useForm } from "react-hook-form";
import { type ExternalLoginProvider, providerLabel } from "@/entities/external-login";
import { notifyDone } from "@/shared/lib/notify";
import { Button, Dialog, FieldError, Input, Label } from "@/shared/ui";
import { type ExternalLoginForm, externalLoginSchema } from "../model/schemas";
import { useSaveExternalLogin } from "../model/use-save-external-login";

/**
 * Client ID и секрет провайдера. Секрет — только на запись: после сохранения не показывается, пустое поле — «не менять». Поле секрета — password,
 * без автозаполнения и без подсказок менеджеров паролей; после сохранения и при закрытии окна форма и состояние запроса очищаются, а запрос не хранится в кэше мутаций
 * (gcTime: 0), чтобы секрет не оставался в памяти страницы. Если на сохранении попросят войти заново, секрет придётся ввести ещё раз: он нигде не хранится.
 */
export function ConfigureExternalLoginButton({ provider }: { provider: ExternalLoginProvider }) {
  const [open, setOpen] = useState(false);
  const mutation = useSaveExternalLogin(provider.alias);
  const schema = useMemo(() => externalLoginSchema(provider.configured), [provider.configured]);
  const form = useForm<ExternalLoginForm>({
    resolver: zodResolver(schema),
    defaultValues: { clientId: provider.clientId ?? "", clientSecret: "" },
  });
  const errors = form.formState.errors;
  const label = providerLabel(provider.alias);

  const reset = () => form.reset({ clientId: provider.clientId ?? "", clientSecret: "" });

  const close = () => {
    setOpen(false);
    reset();
    mutation.reset();
  };

  // При открытии — актуальные данные провайдера (его могли изменить в другой вкладке).
  const show = () => {
    reset();
    setOpen(true);
  };

  const submit = form.handleSubmit((values) =>
    mutation.mutate(
      {
        clientId: values.clientId.trim() || undefined,
        clientSecret: values.clientSecret || undefined,
      },
      {
        onSuccess: (saved) => {
          setOpen(false);
          form.reset({ clientId: saved.clientId ?? "", clientSecret: "" });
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
        title={label}
        description="Данные приложения из кабинета провайдера. Секрет сохраняется один раз и больше не показывается. Если попросят войти заново, секрет придётся ввести ещё раз."
      >
        <form onSubmit={submit} className="grid gap-3" noValidate autoComplete="off">
          <div className="grid gap-1">
            <Label htmlFor={`client-id-${provider.alias}`}>Client ID</Label>
            <Input
              id={`client-id-${provider.alias}`}
              autoComplete="off"
              spellCheck={false}
              aria-invalid={errors.clientId ? true : undefined}
              aria-describedby={`client-id-${provider.alias}-error`}
              {...form.register("clientId")}
            />
            <FieldError
              id={`client-id-${provider.alias}-error`}
              message={errors.clientId?.message}
            />
          </div>
          <div className="grid gap-1">
            <Label htmlFor={`client-secret-${provider.alias}`}>Секрет</Label>
            <Input
              id={`client-secret-${provider.alias}`}
              type="password"
              autoComplete="new-password"
              spellCheck={false}
              data-1p-ignore
              data-lpignore="true"
              data-form-type="other"
              placeholder={provider.secretSet ? "оставьте пустым, чтобы не менять" : undefined}
              aria-invalid={errors.clientSecret ? true : undefined}
              aria-describedby={`client-secret-${provider.alias}-error`}
              {...form.register("clientSecret")}
            />
            <p className="text-xs text-muted-foreground">
              Не короче 16 знаков, без пробелов. Заменить можно только вводом нового.
            </p>
            <FieldError
              id={`client-secret-${provider.alias}-error`}
              message={errors.clientSecret?.message}
            />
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
