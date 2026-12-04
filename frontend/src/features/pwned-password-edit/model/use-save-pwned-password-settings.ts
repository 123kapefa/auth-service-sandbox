import { useMutation, useQueryClient } from "@tanstack/react-query";
import {
  pwnedPasswordSettingsApi,
  pwnedPasswordSettingsQueries,
} from "@/entities/pwned-password-settings";
import { notifyDone, notifyError } from "@/shared/lib/notify";

/** Включить или выключить проверку паролей по базам утечек (PUT /auth/admin/pwned-password-settings). */
export function useSavePwnedPasswordSettings() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (enabled: boolean) => pwnedPasswordSettingsApi.save(enabled),
    onSuccess: (saved) => {
      queryClient.setQueryData(pwnedPasswordSettingsQueries.settings().queryKey, saved);
      notifyDone(
        saved.enabled
          ? "Проверка паролей по базам утечек включена"
          : "Проверка паролей по базам утечек выключена",
      );
    },
    onError: (error) => notifyError("сохранение настройки проверки паролей", error),
  });
}
