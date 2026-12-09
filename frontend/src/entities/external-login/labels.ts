/** Названия провайдеров внешнего входа. */
export const PROVIDER_LABELS: Record<string, string> = {
  yandex: "Яндекс ID",
};

export function providerLabel(alias: string): string {
  return PROVIDER_LABELS[alias] ?? alias;
}
