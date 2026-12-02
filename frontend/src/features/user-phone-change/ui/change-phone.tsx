import { zodResolver } from "@hookform/resolvers/zod";
import { useState } from "react";
import { useForm } from "react-hook-form";
import { type UserDetail } from "@/entities/user";
import { Button, Dialog, FieldError, Input, Label } from "@/shared/ui";
import { type ChangePhoneForm, changePhoneSchema } from "../model/schemas";
import { useChangePhone } from "../model/use-change-phone";

/**
 * «Сменить номер» в карточке: поддержка делает то, что человек делает сам, — по тем же правилам (номер настоящий, другой, не занят,
 * не чаще раза в сутки). Вместо кода на новый номер — повторный ввод номера в окне. Себе — нельзя (кабинет); blocked — почему
 * кнопка неактивна.
 */
export function ChangePhone({ user, blocked }: { user: UserDetail; blocked: string | null }) {
  const [open, setOpen] = useState(false);
  const mutation = useChangePhone(user.id);
  const form = useForm<ChangePhoneForm>({
    resolver: zodResolver(changePhoneSchema),
    defaultValues: { phone: "", confirm: "" },
  });

  const close = (next: boolean) => {
    setOpen(next);
    if (!next) {
      form.reset();
    }
  };

  const submit = form.handleSubmit(({ phone }) =>
    mutation.mutate(phone, { onSuccess: () => close(false) }),
  );

  return (
    <div className="flex flex-wrap items-center gap-3">
      <Button size="sm" variant="outline" disabled={blocked !== null} onClick={() => setOpen(true)}>
        Сменить номер
      </Button>
      {blocked && <span className="text-sm text-muted-foreground">{blocked}</span>}
      <Dialog
        open={open}
        onOpenChange={close}
        eyebrow="Аккаунт"
        title="Сменить номер телефона?"
        description={`Сейчас: ${user.phone ?? "номера нет"}. Логин и коды станут приходить на новый номер, все сессии человека завершатся, ему уйдёт письмо (если почта подтверждена), действие попадёт в журнал.`}
      >
        <form onSubmit={submit} className="grid gap-3" noValidate>
          <div className="grid gap-1">
            <Label htmlFor="new-phone">Новый номер</Label>
            <Input
              id="new-phone"
              type="tel"
              autoComplete="off"
              placeholder="+7 999 000-00-42"
              aria-invalid={form.formState.errors.phone ? true : undefined}
              aria-describedby="new-phone-error"
              {...form.register("phone")}
            />
            <FieldError id="new-phone-error" message={form.formState.errors.phone?.message} />
          </div>
          <div className="grid gap-1">
            <Label htmlFor="confirm-phone">Повторите номер</Label>
            <Input
              id="confirm-phone"
              type="tel"
              autoComplete="off"
              aria-invalid={form.formState.errors.confirm ? true : undefined}
              aria-describedby="confirm-phone-error"
              {...form.register("confirm")}
            />
            <FieldError id="confirm-phone-error" message={form.formState.errors.confirm?.message} />
          </div>
          <div className="flex justify-end gap-2">
            <Button type="button" variant="outline" onClick={() => close(false)}>
              Отмена
            </Button>
            <Button type="submit" variant="destructive" disabled={mutation.isPending}>
              Сменить номер
            </Button>
          </div>
        </form>
      </Dialog>
    </div>
  );
}
