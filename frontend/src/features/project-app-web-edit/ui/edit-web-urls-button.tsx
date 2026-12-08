import { zodResolver } from "@hookform/resolvers/zod";
import { useState } from "react";
import { useForm } from "react-hook-form";
import { parseWebUrls, type ProjectApp } from "@/entities/project-app";
import { notifyDone } from "@/shared/lib/notify";
import { Button, Dialog, FieldError, Label } from "@/shared/ui";
import { type WebUrlsForm, webUrlsSchema } from "../model/schemas";
import { useSetWebUrls } from "../model/use-set-web-urls";

/** Сменить адреса, куда приложение возвращает после входа (заменяются целиком). */
export function EditWebUrlsButton({ app }: { app: ProjectApp }) {
  const [open, setOpen] = useState(false);
  const mutation = useSetWebUrls(app.code);
  const form = useForm<WebUrlsForm>({
    resolver: zodResolver(webUrlsSchema),
    defaultValues: { webUrls: app.webUrls.join("\n") },
  });
  const error = form.formState.errors.webUrls;

  const close = () => {
    setOpen(false);
    form.reset({ webUrls: app.webUrls.join("\n") });
  };

  const submit = form.handleSubmit((values) =>
    mutation.mutate(parseWebUrls(values.webUrls), {
      onSuccess: (saved) => {
        // В форме остаётся то, что записал сервер (он приводит адреса к виду https://хост), а не введённое.
        form.reset({ webUrls: saved.webUrls.join("\n") });
        setOpen(false);
        notifyDone("Адреса сохранены");
      },
    }),
  );

  return (
    <>
      <Button size="sm" variant="outline" onClick={() => setOpen(true)}>
        Адреса
      </Button>
      <Dialog
        open={open}
        onOpenChange={(next) => (next ? setOpen(true) : close())}
        title={`Адреса: ${app.name}`}
        description="Куда вернуть человека после входа. Старые адреса заменяются этим списком."
      >
        <form onSubmit={submit} className="grid gap-3" noValidate>
          <div className="grid gap-1">
            <Label htmlFor={`urls-${app.code}`}>Адреса</Label>
            <textarea
              id={`urls-${app.code}`}
              rows={4}
              className="border border-input bg-background px-3 py-2 text-sm"
              aria-invalid={error ? true : undefined}
              aria-describedby={`urls-${app.code}-error`}
              {...form.register("webUrls")}
            />
            <p className="text-xs text-muted-foreground">
              По одному в строке, не больше пяти. Только https (http — для localhost). Домен с национальными буквами — в виде punycode (xn--…).
            </p>
            <FieldError id={`urls-${app.code}-error`} message={error?.message} />
          </div>
          <div className="flex justify-end gap-2">
            <Button type="button" variant="outline" onClick={close}>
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
