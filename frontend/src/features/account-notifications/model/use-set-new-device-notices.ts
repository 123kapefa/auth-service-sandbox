import { useMutation, useQueryClient } from "@tanstack/react-query";
import {
  accountNotificationsApi,
  accountNotificationsQueries,
} from "@/entities/account-notifications";
import { notifyDone, notifyError } from "@/shared/lib/notify";

/**
 * Включить или выключить уведомление о входе с нового устройства. Выключить можно только после недавнего входа — иначе
 * уведомление с «Войти заново» (notifyError): украденная сессия не заглушит письма о чужих входах.
 */
export function useSetNewDeviceNotices() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: accountNotificationsApi.setNewDevice,
    onSuccess: (settings, enabled) => {
      queryClient.setQueryData(accountNotificationsQueries.settings().queryKey, settings);
      notifyDone(
        enabled
          ? "Уведомления о новых устройствах включены"
          : "Уведомления о новых устройствах выключены",
      );
    },
    onError: (error, enabled) =>
      notifyError(enabled ? "включить уведомления" : "выключить уведомления", error),
  });
}
