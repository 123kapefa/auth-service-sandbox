import { useMutation, useQueryClient } from "@tanstack/react-query";
import {
  externalLoginApi,
  externalLoginQueries,
  type ExternalLoginSave,
} from "@/entities/external-login";
import { notifyError } from "@/shared/lib/notify";

export function useSaveExternalLogin(alias: string) {
  const queryClient = useQueryClient();
  return useMutation({
    // Запрос с секретом не остаётся в кэше мутаций после завершения (по умолчанию он жил бы ещё минуты и был виден в devtools и дампе памяти).
    gcTime: 0,
    mutationFn: (save: ExternalLoginSave) => externalLoginApi.save(alias, save),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: externalLoginQueries.all() });
    },
    onError: (error) => notifyError("сохранить внешний вход", error),
  });
}
