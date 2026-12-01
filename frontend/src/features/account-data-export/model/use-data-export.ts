import { useMutation } from "@tanstack/react-query";
import { accountDataExportApi } from "@/entities/account-data-export";
import { saveBlob } from "@/shared/lib/download";
import { notifyDone, notifyError } from "@/shared/lib/notify";

/** Скачать свои данные: файл сохраняется в браузере под именем из ответа сервиса. */
export function useDataExport() {
  return useMutation({
    mutationFn: accountDataExportApi.download,
    onSuccess: ({ blob, fileName }) => {
      saveBlob(blob, fileName);
      notifyDone(`Файл сохранён: ${fileName}`);
    },
    onError: (error) => notifyError("скачать данные", error),
  });
}
