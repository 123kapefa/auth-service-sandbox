/** Не больше стольких адресов возврата у приложения (как на сервере). */
export const WEB_URLS_MAX = 5;

/** Адреса из поля «по одному в строке» (запятая и пробел тоже разделяют): без пустых и повторов. */
export function parseWebUrls(text: string): string[] {
  return [...new Set(text.split(/[\s,]+/).filter((url) => url.length > 0))];
}
