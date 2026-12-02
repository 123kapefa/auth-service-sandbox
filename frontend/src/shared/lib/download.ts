/** Сохранить файл из памяти страницы: браузер скачивает его под этим именем (адрес объекта живёт только до клика). */
export function saveBlob(blob: Blob, fileName: string): void {
  const url = URL.createObjectURL(blob);
  const link = document.createElement("a");
  link.href = url;
  link.download = fileName;
  link.rel = "noopener";
  document.body.append(link);
  link.click();
  link.remove();
  // Не сразу: часть браузеров (Safari, старый Firefox) обрывает скачивание, если адрес отозван в тот же тик.
  setTimeout(() => URL.revokeObjectURL(url), 10_000);
}
