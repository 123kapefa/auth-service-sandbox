import { useMutation, useQueryClient } from "@tanstack/react-query";
import { externalLoginApi, externalLoginQueries, type EsiaSave } from "@/entities/external-login";
import { notifyError } from "@/shared/lib/notify";

/** Сохранить Госуслуги. Запрос с токеном сервиса подписи не остаётся в кэше мутаций после завершения (gcTime 0). */
export function useSaveEsia() {
  const queryClient = useQueryClient();
  return useMutation({
    gcTime: 0,
    mutationFn: (save: EsiaSave) => externalLoginApi.saveEsia(save),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: externalLoginQueries.all() });
    },
    onError: (error) => notifyError("сохранить Госуслуги", error),
  });
}

/** Проверить подключение по сохранённым значениям; результат (и «checkedAt») подтягивается в список. */
export function useCheckEsia() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => externalLoginApi.checkEsia(),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: externalLoginQueries.all() });
    },
    onError: (error) => notifyError("проверить подключение", error),
  });
}
