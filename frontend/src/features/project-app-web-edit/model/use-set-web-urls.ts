import { useMutation, useQueryClient } from "@tanstack/react-query";
import { projectAppApi, projectAppQueries } from "@/entities/project-app";
import { notifyError } from "@/shared/lib/notify";

export function useSetWebUrls(code: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (webUrls: string[]) => projectAppApi.setWebUrls(code, webUrls),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: projectAppQueries.all() });
    },
    onError: (error) => notifyError("сменить адреса", error),
  });
}
