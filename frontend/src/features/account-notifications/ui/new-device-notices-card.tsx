import { useQuery } from "@tanstack/react-query";
import { accountNotificationsQueries } from "@/entities/account-notifications";
import { Card, CardTitle } from "@/shared/ui";
import { useSetNewDeviceNotices } from "../model/use-set-new-device-notices";

/**
 * Переключатель «Сообщать о входе с нового устройства» (17.2). Настройка читается отдельным запросом: не загрузилась или
 * проект выключил уведомления целиком — карточки нет (страница «Устройства» от неё не зависит).
 */
export function NewDeviceNoticesCard() {
  const settings = useQuery(accountNotificationsQueries.settings());
  const set = useSetNewDeviceNotices();

  if (!settings.data?.newDeviceAvailable) {
    return null;
  }

  return (
    <Card aria-label="Уведомления">
      <CardTitle>Уведомления</CardTitle>
      <label className="flex items-start gap-3 text-sm">
        <input
          type="checkbox"
          className="mt-0.5"
          checked={settings.data.newDevice}
          disabled={set.isPending}
          onChange={(event) => set.mutate(event.target.checked)}
        />
        <span>
          <span className="font-semibold">Сообщать о входе с нового устройства</span>
          <span className="block text-xs text-muted-foreground">
            Письмо на подтверждённую почту со ссылкой на эту страницу; если почты нет — SMS на
            номер. Если вход был не ваш, завершите ту сессию и смените пароль. Выключить можно сразу
            после входа.
          </span>
        </span>
      </label>
    </Card>
  );
}
