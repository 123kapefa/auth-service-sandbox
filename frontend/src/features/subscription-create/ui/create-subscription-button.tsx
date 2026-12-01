import { zodResolver } from "@hookform/resolvers/zod";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useForm } from "react-hook-form";
import {
  type IssuedSubscription,
  SubscriptionSecretDialog,
  subscriptionQueries,
} from "@/entities/event-subscription";
import { Button, Dialog, FieldError, Input, Label } from "@/shared/ui";
import { type SubscriptionForm, subscriptionSchema } from "../model/schemas";
import { useCreateSubscription } from "../model/use-create-subscription";

/** Новая подписка: название, адрес получателя, какие события и (необязательно) только одно приложение → ключ подписи (один раз). */
export function CreateSubscriptionButton() {
  const [open, setOpen] = useState(false);
  const [issued, setIssued] = useState<IssuedSubscription | null>(null);
  const types = useQuery({ ...subscriptionQueries.eventTypes(), enabled: open });
  const mutation = useCreateSubscription();
  const form = useForm<SubscriptionForm>({
    resolver: zodResolver(subscriptionSchema),
    defaultValues: { name: "", url: "", app: "", eventTypes: [] },
  });
  const errors = form.formState.errors;

  const close = () => {
    setOpen(false);
    form.reset();
  };

  const submit = form.handleSubmit((values) =>
    mutation.mutate(
      {
        name: values.name.trim(),
        url: values.url.trim(),
        app: values.app.trim() === "" ? null : values.app.trim(),
        eventTypes: values.eventTypes,
      },
      {
        onSuccess: (result) => {
          close();
          setIssued(result);
          mutation.reset(); // ключ — только в окне, не в состоянии мутации
        },
      },
    ),
  );

  return (
    <>
      <Button size="sm" onClick={() => setOpen(true)}>
        Добавить подписку
      </Button>
      <Dialog
        open={open}
        onOpenChange={(next) => (next ? setOpen(true) : close())}
        title="Новая подписка"
        description="Сервис получит событие запросом POST на адрес, подписанным ключом подписки."
      >
        <form onSubmit={submit} className="grid gap-3" noValidate>
          <div className="grid gap-1">
            <Label htmlFor="subscription-name">Название</Label>
            <Input
              id="subscription-name"
              placeholder="Профили"
              aria-invalid={errors.name ? true : undefined}
              aria-describedby="subscription-name-error"
              {...form.register("name")}
            />
            <FieldError id="subscription-name-error" message={errors.name?.message} />
          </div>
          <div className="grid gap-1">
            <Label htmlFor="subscription-url">Адрес получателя</Label>
            <Input
              id="subscription-url"
              placeholder="https://profiles.example.com/auth-events"
              aria-invalid={errors.url ? true : undefined}
              aria-describedby="subscription-url-error"
              {...form.register("url")}
            />
            <FieldError id="subscription-url-error" message={errors.url?.message} />
          </div>
          <div className="grid gap-1">
            <Label htmlFor="subscription-app">Только приложение (необязательно)</Label>
            <Input
              id="subscription-app"
              placeholder="sandbox-bff"
              aria-invalid={errors.app ? true : undefined}
              aria-describedby="subscription-app-error"
              {...form.register("app")}
            />
            <FieldError id="subscription-app-error" message={errors.app?.message} />
          </div>
          <fieldset className="grid gap-2">
            <legend className="mb-1 text-sm font-medium">События (ничего не отмечено — все)</legend>
            {(types.data ?? []).map((type) => (
              <label key={type.type} className="flex items-start gap-2 text-sm">
                <input
                  type="checkbox"
                  value={type.type}
                  className="mt-1"
                  {...form.register("eventTypes")}
                />
                <span>
                  <span className="font-mono">{type.type}</span>
                  <span className="block text-xs text-muted-foreground">{type.description}</span>
                </span>
              </label>
            ))}
          </fieldset>
          <div className="flex justify-end gap-2">
            <Button type="button" variant="outline" onClick={close}>
              Отмена
            </Button>
            <Button type="submit" disabled={mutation.isPending}>
              Создать подписку
            </Button>
          </div>
        </form>
      </Dialog>
      <SubscriptionSecretDialog issued={issued} onClose={() => setIssued(null)} />
    </>
  );
}
