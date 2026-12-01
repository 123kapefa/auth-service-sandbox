import { z } from "zod";
import {
  CONSENT_LIMITS,
  type ConsentSettings,
  type ConsentSettingsChanges,
} from "@/entities/consent-settings";

/** Https-ссылка с хостом — как проверяет сервис. */
const isHttps = (value: string) => {
  try {
    const url = new URL(value);
    return url.protocol === "https:" && url.host !== "";
  } catch {
    return false;
  }
};

/** Поля формы — строки (как в полях ввода). Включено — версия и ссылка обязательны. */
export const consentSettingsSchema = z
  .object({
    enabled: z.boolean(),
    version: z
      .string()
      .trim()
      .max(CONSENT_LIMITS.version, `Не больше ${CONSENT_LIMITS.version} символов`),
    url: z.string().trim().max(CONSENT_LIMITS.url, `Не больше ${CONSENT_LIMITS.url} символов`),
    text: z.string().max(CONSENT_LIMITS.text, `Не больше ${CONSENT_LIMITS.text} символов`),
  })
  .superRefine((form, ctx) => {
    if (form.enabled && form.version === "") {
      ctx.addIssue({ code: "custom", path: ["version"], message: "Укажите версию документа" });
    }

    if (form.enabled && form.url === "") {
      ctx.addIssue({ code: "custom", path: ["url"], message: "Укажите ссылку на документ" });
    } else if (form.url !== "" && !isHttps(form.url)) {
      ctx.addIssue({
        code: "custom",
        path: ["url"],
        message: "Ссылка должна начинаться с https://",
      });
    }
  });

export type ConsentSettingsForm = z.infer<typeof consentSettingsSchema>;

export const toForm = (settings: ConsentSettings): ConsentSettingsForm => ({
  enabled: settings.enabled,
  version: settings.version,
  url: settings.url,
  text: settings.text ?? "",
});

export const fromForm = (form: ConsentSettingsForm): ConsentSettingsChanges => ({
  enabled: form.enabled,
  version: form.version.trim(),
  url: form.url.trim(),
  text: form.text.trim() === "" ? null : form.text.trim(),
});

/** Смена версии при включённом согласии: все согласятся заново при следующем входе. */
export const isVersionChange = (saved: ConsentSettings, next: ConsentSettingsChanges) =>
  next.enabled && saved.version !== "" && saved.version !== next.version;
