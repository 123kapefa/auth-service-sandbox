import { AxiosError } from "axios";
import { apiClient, EnvelopeError, type Envelope } from "@/shared/api";

/** Файл выгрузки: содержимое и имя, под которым его сохранить. */
export interface DataExportFile {
  blob: Blob;
  fileName: string;
}

const FILE_NAME = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i;

/** Имя из Content-Disposition; нет заголовка — `my-data-<дата>.json`. */
export function fileNameOf(contentDisposition: unknown, now = new Date()): string {
  const match = typeof contentDisposition === "string" ? FILE_NAME.exec(contentDisposition) : null;
  return match?.[1] ?? `my-data-${now.toISOString().slice(0, 10)}.json`;
}

// FileReader, а не Blob.text(): работает во всех браузерах и в тестовом окружении.
const readText = (blob: Blob) =>
  new Promise<string>((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result));
    reader.onerror = () => reject(reader.error ?? new Error("Не удалось прочитать ответ"));
    reader.readAsText(blob);
  });

/**
 * Ошибка при скачивании файла приходит тоже файлом (blob): разбираем её как обычный ответ с ошибкой, чтобы показать
 * сообщение сервиса («Слишком много запросов…»), а не «Request failed with status code 429».
 */
async function toEnvelopeError(error: unknown): Promise<unknown> {
  if (!(error instanceof AxiosError) || !(error.response?.data instanceof Blob)) {
    return error;
  }

  try {
    const body = JSON.parse(await readText(error.response.data)) as Envelope<unknown>;
    return body.error ? new EnvelopeError(body.error, error.response.status) : error;
  } catch {
    return error;
  }
}

export const accountDataExportApi = {
  /** Выгрузить свои данные (GET /me/data-export): JSON-файл, сервис собирает его по сессии — чужое выгрузить нельзя. */
  download: async (): Promise<DataExportFile> => {
    try {
      const response = await apiClient.get<Blob>("/me/data-export", { responseType: "blob" });
      return {
        blob: response.data,
        fileName: fileNameOf(response.headers["content-disposition"]),
      };
    } catch (error) {
      throw await toEnvelopeError(error);
    }
  },
};
