import { z } from "zod";

/** Как на сервере: Client ID — латиница, цифры, точка, дефис, подчёркивание; секрет — печатные знаки ASCII без пробелов, 16–200, без «${». */
export const CLIENT_ID_PATTERN = /^[A-Za-z0-9._-]+$/;
export const SECRET_PATTERN = /^[\x21-\x7E]+$/;
export const SECRET_MIN = 16;
export const SECRET_MAX = 200;

/**
 * Форма провайдера. Пустое поле у настроенного провайдера — «не менять»; при первом сохранении нужны Client ID и секрет.
 * Секрет не обрезается: пробел по краям — ошибка (вставка с лишним переводом строки), а не молчаливая правка.
 */
export function externalLoginSchema(configured: boolean) {
  return z.object({
    clientId: z
      .string()
      .trim()
      .max(100, "Не больше 100 символов")
      .refine(
        (value) => value === "" || CLIENT_ID_PATTERN.test(value),
        "Латиница, цифры, точка, дефис и подчёркивание",
      )
      .refine((value) => configured || value !== "", "Нужен Client ID"),
    clientSecret: z
      .string()
      .max(SECRET_MAX, `Не больше ${SECRET_MAX} знаков`)
      .refine(
        (value) => value === "" || value.length >= SECRET_MIN,
        `Не короче ${SECRET_MIN} знаков`,
      )
      .refine(
        (value) => value === "" || SECRET_PATTERN.test(value),
        "Без пробелов и переводов строки",
      )
      .refine((value) => !value.includes("${"), "Нельзя использовать «${»")
      .refine((value) => configured || value !== "", "Нужен секрет"),
  });
}

export type ExternalLoginForm = z.infer<ReturnType<typeof externalLoginSchema>>;
