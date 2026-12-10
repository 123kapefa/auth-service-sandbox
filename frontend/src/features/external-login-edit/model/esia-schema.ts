import { z } from "zod";
import { CLIENT_ID_PATTERN, SECRET_PATTERN } from "./schemas";

/** Как на сервере: хэш сертификата — 64 или 128 шестнадцатеричных знаков (ГОСТ Р 34.11-2012); токен сервиса подписи — 16–500 знаков без пробелов и «${». */
export const HASH_PATTERN = /^(?:[0-9A-Fa-f]{64}|[0-9A-Fa-f]{128})$/;
export const TOKEN_MIN = 16;
export const TOKEN_MAX = 500;
export const ENVIRONMENTS = [
  { value: "test", label: "Тестовая (esia-portal1.test.gosuslugi.ru)" },
  { value: "prod", label: "Промышленная (esia.gosuslugi.ru)" },
] as const;

/** Адрес сервиса подписи — по форме, как на сервере: http(s) без логина, параметров и фрагмента. Политику (не localhost, служебные адреса, http только во внутренней сети) применяет плагин. */
export function isSignerUrl(value: string): boolean {
  try {
    const url = new URL(value);
    return (
      (url.protocol === "https:" || url.protocol === "http:") &&
      url.hostname !== "" &&
      url.username === "" &&
      url.password === "" &&
      url.search === "" &&
      url.hash === ""
    );
  } catch {
    return false;
  }
}

/**
 * Форма Госуслуг. Пустое поле у настроенного провайдера — «не менять»; при первом сохранении нужны мнемоника, адрес сервиса подписи, хэш сертификата и среда.
 * Токен не обрезается: пробел по краям — ошибка (вставка с лишним переводом строки), а не молчаливая правка. «Задать токен» вместе с «удалить токен» — противоречие.
 */
export function esiaSchema(configured: boolean) {
  return z
    .object({
      clientId: z
        .string()
        .trim()
        .max(100, "Не больше 100 символов")
        .refine(
          (value) => value === "" || CLIENT_ID_PATTERN.test(value),
          "Латиница, цифры, точка, дефис и подчёркивание",
        )
        .refine((value) => configured || value !== "", "Нужна мнемоника системы"),
      environment: z
        .string()
        .refine(
          (value): boolean => value === "" || value === "test" || value === "prod",
          "Тестовая или промышленная",
        )
        .refine((value) => configured || value !== "", "Выберите среду"),
      signerUrl: z
        .string()
        .trim()
        .max(300, "Не больше 300 символов")
        .refine(
          (value) => value === "" || isSignerUrl(value),
          "Адрес вида https://signer.example.com/sign — без логина и параметров",
        )
        .refine((value) => configured || value !== "", "Нужен адрес сервиса подписи"),
      signerToken: z
        .string()
        .max(TOKEN_MAX, `Не больше ${TOKEN_MAX} знаков`)
        .refine(
          (value) => value === "" || value.length >= TOKEN_MIN,
          `Не короче ${TOKEN_MIN} знаков`,
        )
        .refine(
          (value) => value === "" || SECRET_PATTERN.test(value),
          "Без пробелов и переводов строки",
        )
        .refine((value) => !value.includes("${"), "Нельзя использовать «${»"),
      removeSignerToken: z.boolean(),
      certificateHash: z
        .string()
        .trim()
        .refine(
          (value) => value === "" || HASH_PATTERN.test(value),
          "64 или 128 шестнадцатеричных знаков",
        )
        .refine((value) => configured || value !== "", "Нужен хэш сертификата"),
    })
    .refine((values) => !(values.signerToken !== "" && values.removeSignerToken), {
      message: "Задайте новый токен или удалите прежний — не оба сразу",
      path: ["removeSignerToken"],
    });
}

export type EsiaForm = z.infer<ReturnType<typeof esiaSchema>>;
