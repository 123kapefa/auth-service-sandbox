import { zodResolver } from "@hookform/resolvers/zod";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useForm, useWatch } from "react-hook-form";
import {
  InvitationLinkDialog,
  invitationQueries,
  type IssuedInvitation,
} from "@/entities/invitation";
import { Button, Dialog, FieldError, Input, Label } from "@/shared/ui";
import { type InvitationForm, invitationSchema } from "../model/schemas";
import { useCreateInvitation } from "../model/use-create-invitation";

/** Пригласить сотрудника: почта или номер, роли приложения, срок → ссылка (показывается один раз, в отдельном окне). */
export function CreateInvitationButton({ clientId }: { clientId: string }) {
  const [open, setOpen] = useState(false);
  const [issued, setIssued] = useState<IssuedInvitation | null>(null);
  const roles = useQuery({ ...invitationQueries.roles(clientId), enabled: open });
  const mutation = useCreateInvitation(clientId);
  const form = useForm<InvitationForm>({
    resolver: zodResolver(invitationSchema),
    defaultValues: { channel: "email", address: "", roles: [], days: "" },
  });
  const errors = form.formState.errors;
  const channel = useWatch({ control: form.control, name: "channel" });

  const close = () => {
    setOpen(false);
    form.reset();
  };

  const submit = form.handleSubmit((values) =>
    mutation.mutate(
      {
        channel: values.channel,
        address: values.address.trim(),
        roles: values.roles,
        expiresInDays: values.days ? Number(values.days) : undefined,
      },
      {
        onSuccess: (result) => {
          close();
          setIssued(result);
          mutation.reset(); // ссылка — только в окне, не в состоянии мутации
        },
      },
    ),
  );

  return (
    <>
      <Button size="sm" onClick={() => setOpen(true)}>
        Пригласить
      </Button>
      <Dialog
        open={open}
        onOpenChange={(next) => (next ? setOpen(true) : close())}
        title="Пригласить сотрудника"
        description="Человек получит ссылку, войдёт по ней — и роли выдадутся сами. Принять может только тот, у кого подтверждён этот адрес."
      >
        <form onSubmit={submit} className="grid gap-3" noValidate>
          <fieldset className="flex gap-4">
            <legend className="mb-1 text-sm font-medium">Куда</legend>
            <label className="flex items-center gap-2 text-sm">
              <input type="radio" value="email" {...form.register("channel")} />
              На почту
            </label>
            <label className="flex items-center gap-2 text-sm">
              <input type="radio" value="phone" {...form.register("channel")} />
              На номер
            </label>
          </fieldset>
          <div className="grid gap-1">
            <Label htmlFor="invitation-address">{channel === "email" ? "Почта" : "Номер"}</Label>
            <Input
              id="invitation-address"
              placeholder={channel === "email" ? "name@example.com" : "+7 999 000-00-10"}
              aria-invalid={errors.address ? true : undefined}
              aria-describedby="invitation-address-error"
              {...form.register("address")}
            />
            <FieldError id="invitation-address-error" message={errors.address?.message} />
          </div>
          <fieldset className="grid gap-2">
            <legend className="mb-1 text-sm font-medium">Роли</legend>
            {roles.isPending ? (
              <span className="text-sm text-muted-foreground">Загрузка…</span>
            ) : roles.isError ? (
              <span className="text-sm">Не удалось загрузить роли</span>
            ) : (
              roles.data.map((role) => (
                <label key={role.name} className="flex items-start gap-2 text-sm">
                  <input
                    type="checkbox"
                    value={role.name}
                    className="mt-1"
                    {...form.register("roles")}
                  />
                  <span>
                    {role.name}
                    {role.description && (
                      <span className="block text-xs text-muted-foreground">
                        {role.description}
                      </span>
                    )}
                  </span>
                </label>
              ))
            )}
            <FieldError id="invitation-roles-error" message={errors.roles?.message} />
          </fieldset>
          <div className="grid gap-1">
            <Label htmlFor="invitation-days">Срок, дней</Label>
            <Input
              id="invitation-days"
              inputMode="numeric"
              placeholder="7"
              aria-invalid={errors.days ? true : undefined}
              aria-describedby="invitation-days-error"
              {...form.register("days")}
            />
            <FieldError id="invitation-days-error" message={errors.days?.message} />
          </div>
          <div className="flex justify-end gap-2">
            <Button type="button" variant="outline" onClick={close}>
              Отмена
            </Button>
            <Button type="submit" disabled={mutation.isPending}>
              Создать ссылку
            </Button>
          </div>
        </form>
      </Dialog>
      <InvitationLinkDialog issued={issued} onClose={() => setIssued(null)} />
    </>
  );
}
