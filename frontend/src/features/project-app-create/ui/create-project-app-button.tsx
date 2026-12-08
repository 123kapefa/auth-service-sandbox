import { zodResolver } from "@hookform/resolvers/zod";
import { useState } from "react";
import { useForm } from "react-hook-form";
import { parseWebUrls } from "@/entities/project-app";
import { notifyDone } from "@/shared/lib/notify";
import { Button, Dialog, FieldError, Input, Label } from "@/shared/ui";
import { type ProjectAppForm, projectAppSchema } from "../model/schemas";
import { useCreateProjectApp } from "../model/use-create-project-app";

/** Новое приложение проекта: код, название, роль по умолчанию и адреса возврата после входа. */
export function CreateProjectAppButton() {
  const [open, setOpen] = useState(false);
  const mutation = useCreateProjectApp();
  const form = useForm<ProjectAppForm>({
    resolver: zodResolver(projectAppSchema),
    defaultValues: { code: "", name: "", defaultRole: "", webUrls: "" },
  });
  const errors = form.formState.errors;

  const close = () => {
    setOpen(false);
    form.reset();
  };

  const submit = form.handleSubmit((values) =>
    mutation.mutate(
      {
        code: values.code,
        name: values.name.trim(),
        defaultRole: values.defaultRole.trim() || undefined,
        webUrls: parseWebUrls(values.webUrls),
      },
      {
        onSuccess: (app) => {
          close();
          notifyDone(`Приложение «${app.name}» создано`);
        },
      },
    ),
  );

  return (
    <>
      <Button size="sm" onClick={() => setOpen(true)}>
        Создать приложение
      </Button>
      <Dialog
        open={open}
        onOpenChange={(next) => (next ? setOpen(true) : close())}
        title="Новое приложение"
        description="Приложение получит вход через сервис, роли и права. Код потом не меняется."
      >
        <form onSubmit={submit} className="grid gap-3" noValidate>
          <div className="grid gap-1">
            <Label htmlFor="app-code">Код</Label>
            <Input
              id="app-code"
              placeholder="orders"
              aria-invalid={errors.code ? true : undefined}
              aria-describedby="app-code-error"
              {...form.register("code")}
            />
            <FieldError id="app-code-error" message={errors.code?.message} />
          </div>
          <div className="grid gap-1">
            <Label htmlFor="app-name">Название</Label>
            <Input
              id="app-name"
              placeholder="Заказы"
              aria-invalid={errors.name ? true : undefined}
              aria-describedby="app-name-error"
              {...form.register("name")}
            />
            <FieldError id="app-name-error" message={errors.name?.message} />
          </div>
          <div className="grid gap-1">
            <Label htmlFor="app-role">Роль по умолчанию (необязательно)</Label>
            <Input
              id="app-role"
              placeholder="employee"
              aria-invalid={errors.defaultRole ? true : undefined}
              aria-describedby="app-role-error"
              {...form.register("defaultRole")}
            />
            <p className="text-xs text-muted-foreground">
              Роль получат сразу все люди проекта, в том числе уже существующие. Без неё доступ выдаётся вручную.
            </p>
            <FieldError id="app-role-error" message={errors.defaultRole?.message} />
          </div>
          <div className="grid gap-1">
            <Label htmlFor="app-urls">Адреса приложения (необязательно)</Label>
            <textarea
              id="app-urls"
              rows={3}
              placeholder="https://orders.example.com"
              className="border border-input bg-background px-3 py-2 text-sm"
              aria-invalid={errors.webUrls ? true : undefined}
              aria-describedby="app-urls-error"
              {...form.register("webUrls")}
            />
            <p className="text-xs text-muted-foreground">
              Куда вернуть человека после входа: по одному в строке, не больше пяти. Только https
              (http — для localhost).
            </p>
            <FieldError id="app-urls-error" message={errors.webUrls?.message} />
          </div>
          <div className="flex justify-end gap-2">
            <Button type="button" variant="outline" onClick={close}>
              Отмена
            </Button>
            <Button type="submit" disabled={mutation.isPending}>
              Создать
            </Button>
          </div>
        </form>
      </Dialog>
    </>
  );
}
