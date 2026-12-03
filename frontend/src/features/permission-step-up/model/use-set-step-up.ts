import { useMutation, useQueryClient } from "@tanstack/react-query";
import {
  appCatalogApi,
  appCatalogQueries,
  STEP_UP_LABELS,
  type StepUpLevel,
} from "@/entities/app-catalog";
import { notifyDone, notifyError } from "@/shared/lib/notify";

export function useSetStepUp(clientId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ name, level }: { name: string; level: StepUpLevel }) =>
      appCatalogApi.setPermissionStepUp(clientId, name, level),
    onSuccess: async (_list, { name, level }) => {
      await queryClient.invalidateQueries({ queryKey: appCatalogQueries.all(clientId) });
      notifyDone(`Подтверждение для ${name}: ${STEP_UP_LABELS[level].toLowerCase()}`);
    },
    onError: (error) => notifyError("изменить подтверждение действия", error),
  });
}
