import { useState } from "react";
import { type SecondFactorSettings } from "@/entities/sign-in-settings";
import { Badge, Button, Card, CardTitle, ConfirmDialog } from "@/shared/ui";
import { useSaveSecondFactor } from "../model/use-save-second-factor";

/**
 * «Второй фактор для администраторов»: требовать приложение-аутентификатор или ключ доступа у людей с ролью, дающей
 * право управлять ролями, учётными данными людей, способами входа или сервисами проекта в любом приложении проекта. Покупатели и ключи сервисов не
 * затронуты. Включение — с предупреждением: такие люди при следующем входе не войдут, пока не настроят фактор.
 */
export function AdminSecondFactorCard({ settings }: { settings: SecondFactorSettings }) {
  const mutation = useSaveSecondFactor();
  const [confirm, setConfirm] = useState(false);

  const turnOff = () => mutation.mutate({ enabled: false });

  return (
    <Card aria-label="Второй фактор для администраторов">
      <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
        <div>
          <CardTitle className="mb-1">Второй фактор для администраторов</CardTitle>
          <p className="max-w-3xl text-sm text-muted-foreground">
            Люди с ролью, которая даёт управление ролями (<code>users.roles.manage</code>,{" "}
            <code>roles.manage</code>), учётными данными людей (
            <code>users.credentials.manage</code>
            ), способами входа (<code>sign-in.manage</code>) или сервисами проекта (
            <code>services.manage</code>), смогут войти только со вторым фактором:
            приложением-аутентификатором или ключом доступа. Код на телефон или почту фактором не
            считается. Покупатели и ключи сервисов не затронуты. Включить требование можно, когда
            второй фактор настроен у вас самого; менять настройку — после недавнего входа. Уже
            выданные токены и сессии приложений не прерываются; повторный вход по открытой сессии
            единого входа потребует второго фактора.
          </p>
        </div>
        <Button
          type="button"
          variant={settings.enabled ? "outline" : "default"}
          disabled={mutation.isPending}
          onClick={() => (settings.enabled ? turnOff() : setConfirm(true))}
        >
          {settings.enabled ? "Выключить" : "Включить"}
        </Button>
      </div>
      <div className="flex flex-wrap items-center gap-2.5 text-sm">
        <span className="text-muted-foreground">Требовать второй фактор</span>
        <Badge variant={settings.enabled ? "solid" : "warning"}>
          {settings.enabled ? "включено" : "выключено"}
        </Badge>
      </div>
      <p className="mt-3 text-sm text-muted-foreground">
        Внешний вход (Яндекс ID, Госуслуги) требование не обходит: второй фактор у провайдера не
        считается.
      </p>

      <ConfirmDialog
        open={confirm}
        onOpenChange={setConfirm}
        title="Включить второй фактор для администраторов?"
        description="Админы без второго фактора при следующем входе будут вынуждены настроить его: приложение-аутентификатор или ключ доступа. Пока не настроят, войти не смогут."
        confirmLabel="Включить"
        pending={mutation.isPending}
        onConfirm={() => mutation.mutate({ enabled: true }, { onSettled: () => setConfirm(false) })}
      />
    </Card>
  );
}
