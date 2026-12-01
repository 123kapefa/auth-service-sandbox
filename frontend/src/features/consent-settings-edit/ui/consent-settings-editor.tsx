import { zodResolver } from "@hookform/resolvers/zod";
import { useState } from "react";
import { useForm, useWatch } from "react-hook-form";
import { type ConsentSettings, type ConsentSettingsChanges } from "@/entities/consent-settings";
import {
  Badge,
  Button,
  Card,
  CardTitle,
  ConfirmDialog,
  FieldError,
  Input,
  Textarea,
} from "@/shared/ui";
import {
  type ConsentSettingsForm as Form,
  consentSettingsSchema,
  fromForm,
  isVersionChange,
  toForm,
} from "../model/schemas";
import { useSaveConsentSettings } from "../model/use-save-consent-settings";

const row = "grid items-start gap-x-6 gap-y-1 sm:grid-cols-[14rem_minmax(0,1fr)]";

/**
 * Согласие на обработку персональных данных (152-ФЗ): включено ли, версия документа, ссылка и текст. Смена версии при
 * включённом согласии заставляет всех согласиться заново — перед сохранением спрашиваем.
 */
export function ConsentSettingsEditor({ settings }: { settings: ConsentSettings }) {
  const mutation = useSaveConsentSettings();
  const [pending, setPending] = useState<ConsentSettingsChanges | null>(null);
  const form = useForm<Form>({
    resolver: zodResolver(consentSettingsSchema),
    defaultValues: toForm(settings),
  });
  const values = useWatch({ control: form.control }) as Form;
  const { errors, isDirty } = form.formState;

  const save = (changes: ConsentSettingsChanges) =>
    mutation.mutate(changes, {
      onSuccess: (saved) => {
        setPending(null);
        form.reset(toForm(saved));
      },
      onError: () => setPending(null),
    });

  const submit = form.handleSubmit((submitted) => {
    const changes = fromForm(submitted);
    if (isVersionChange(settings, changes)) {
      setPending(changes);
    } else {
      save(changes);
    }
  });

  return (
    <form
      onSubmit={submit}
      className="grid gap-4"
      noValidate
      aria-label="Согласие на обработку данных"
    >
      <Card aria-label="Согласие">
        <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
          <div>
            <CardTitle className="mb-1">Согласие на обработку персональных данных</CardTitle>
            <p className="text-sm text-muted-foreground">
              При входе человек увидит документ и согласится; запись — версия, время и способ входа
              — хранится в его учётной записи и видна в карточке пользователя.
            </p>
          </div>
          <div className="flex flex-wrap gap-2">
            {isDirty && (
              <Button type="button" variant="outline" onClick={() => form.reset(toForm(settings))}>
                Отменить изменения
              </Button>
            )}
            <Button type="submit" disabled={mutation.isPending || !isDirty}>
              Сохранить
            </Button>
          </div>
        </div>

        <div className="grid gap-3 text-sm">
          <div className={row}>
            <span className="text-muted-foreground">Спрашивать согласие</span>
            <label className="flex flex-wrap items-center gap-2.5">
              <input
                type="checkbox"
                aria-label="Спрашивать согласие"
                {...form.register("enabled")}
              />
              <Badge variant={values.enabled ? "solid" : "warning"}>
                {values.enabled ? "включено" : "выключено"}
              </Badge>
            </label>
          </div>

          <div className={row}>
            <label htmlFor="consent-version" className="pt-2 text-muted-foreground">
              Версия документа
            </label>
            <div className="grid gap-1">
              <Input
                id="consent-version"
                className="h-9 w-48 font-mono"
                placeholder="2026-12-01"
                aria-invalid={errors.version ? true : undefined}
                aria-describedby="consent-version-error consent-version-hint"
                {...form.register("version")}
              />
              <p id="consent-version-hint" className="text-xs text-muted-foreground">
                Смена версии заставит всех пользователей согласиться заново при следующем входе.
              </p>
              <FieldError id="consent-version-error" message={errors.version?.message} />
            </div>
          </div>

          <div className={row}>
            <label htmlFor="consent-url" className="pt-2 text-muted-foreground">
              Ссылка на документ
            </label>
            <div className="grid gap-1">
              <Input
                id="consent-url"
                className="h-9 max-w-xl font-mono"
                placeholder="https://example.com/privacy"
                aria-invalid={errors.url ? true : undefined}
                aria-describedby="consent-url-error"
                {...form.register("url")}
              />
              <FieldError id="consent-url-error" message={errors.url?.message} />
            </div>
          </div>

          <div className={row}>
            <label htmlFor="consent-text" className="pt-2 text-muted-foreground">
              Текст согласия
            </label>
            <div className="grid gap-1">
              <Textarea
                id="consent-text"
                className="max-w-xl"
                rows={4}
                placeholder="Необязательно: короткий текст под галочкой"
                aria-invalid={errors.text ? true : undefined}
                aria-describedby="consent-text-error"
                {...form.register("text")}
              />
              <FieldError id="consent-text-error" message={errors.text?.message} />
            </div>
          </div>
        </div>
      </Card>

      <ConfirmDialog
        open={pending !== null}
        onOpenChange={(open) => !open && setPending(null)}
        title="Сменить версию документа?"
        description="Смена версии заставит всех пользователей согласиться заново при следующем входе."
        confirmLabel="Сменить версию"
        pending={mutation.isPending}
        onConfirm={() => pending && save(pending)}
      />
    </form>
  );
}
