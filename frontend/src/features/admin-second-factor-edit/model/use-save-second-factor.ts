import { useMutation, useQueryClient } from "@tanstack/react-query";
import {
  type SecondFactorSettings,
  signInSettingsApi,
  signInSettingsQueries,
} from "@/entities/sign-in-settings";
import { userQueries } from "@/entities/user";
import { notifyDone, notifyError } from "@/shared/lib/notify";

/** Сохранить требование второго фактора (PUT /auth/admin/second-factor-settings): плагин применит его со следующего входа. */
export function useSaveSecondFactor() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (settings: SecondFactorSettings) => signInSettingsApi.saveSecondFactor(settings),
    onSuccess: async (saved) => {
      queryClient.setQueryData(signInSettingsQueries.secondFactor().queryKey, saved);
      // Пометка «обязателен по роли» в открытых карточках пользователей зависит от настройки.
      await queryClient.invalidateQueries({ queryKey: userQueries.all() });
      notifyDone(
        saved.enabled
          ? "Второй фактор для ролей с правами управления включён"
          : "Второй фактор для ролей с правами управления выключен",
      );
    },
    onError: (error) => notifyError("сохранение требования второго фактора", error),
  });
}
