import { useMutation, useQueryClient } from "@tanstack/react-query";
import { phoneSettingsApi, phoneSettingsQueries } from "@/entities/phone-settings";
import { notifyDone, notifyError } from "@/shared/lib/notify";

/** Выбрать страну по умолчанию для поля номера (PUT /auth/admin/phone-settings): страница входа читает её при открытии. */
export function useSavePhoneSettings() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (defaultCountry: string) => phoneSettingsApi.save(defaultCountry),
    onSuccess: (saved) => {
      queryClient.setQueryData(phoneSettingsQueries.settings().queryKey, saved);
      notifyDone("Страна по умолчанию сохранена");
    },
    onError: (error) => notifyError("сохранение страны по умолчанию", error),
  });
}
