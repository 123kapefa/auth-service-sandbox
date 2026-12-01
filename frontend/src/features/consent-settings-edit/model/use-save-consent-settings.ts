import { useMutation, useQueryClient } from "@tanstack/react-query";
import {
  consentSettingsApi,
  consentSettingsQueries,
  type ConsentSettingsChanges,
} from "@/entities/consent-settings";
import { notifyDone, notifyError } from "@/shared/lib/notify";

/** Сохранить настройки согласия (PUT /auth/admin/consent-settings): плагин спросит согласие при следующем входе. */
export function useSaveConsentSettings() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (changes: ConsentSettingsChanges) => consentSettingsApi.save(changes),
    onSuccess: (saved) => {
      queryClient.setQueryData(consentSettingsQueries.settings().queryKey, saved);
      notifyDone("Настройки согласия сохранены");
    },
    onError: (error) => notifyError("сохранение настроек согласия", error),
  });
}
