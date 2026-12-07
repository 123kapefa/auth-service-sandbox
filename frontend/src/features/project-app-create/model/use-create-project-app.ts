import { useMutation, useQueryClient } from "@tanstack/react-query";
import { projectAppApi, projectAppQueries, type ProjectAppDraft } from "@/entities/project-app";
import { notifyError } from "@/shared/lib/notify";

export function useCreateProjectApp() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (draft: ProjectAppDraft) => projectAppApi.create(draft),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: projectAppQueries.all() });
    },
    onError: (error) => notifyError("создать приложение", error),
  });
}
