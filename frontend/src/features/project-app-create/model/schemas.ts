import { z } from "zod";
import { parseWebUrls, WEB_URLS_MAX } from "@/entities/project-app";

/** Как на сервере: строчная латиница, цифры, дефис; с буквы, не кончается дефисом; 2–40 символов. */
export const APP_CODE_PATTERN = /^[a-z][a-z0-9-]{0,38}[a-z0-9]$/;

const WEB_URL_PATTERN = /^https?:\/\/[^\s/?#*]+\/?$/i;

export const projectAppSchema = z.object({
  code: z
    .string()
    .max(40, "Не больше 40 символов")
    .regex(APP_CODE_PATTERN, "Строчная латиница, цифры и дефис, например orders"),
  name: z.string().trim().min(1, "Нужно название").max(100, "Не больше 100 символов"),
  defaultRole: z.string().trim().max(63, "Не больше 63 символов"),
  webUrls: z.string().superRefine((text, context) => {
    const urls = parseWebUrls(text);
    if (urls.length > WEB_URLS_MAX) {
      context.addIssue({ code: "custom", message: `Не больше ${WEB_URLS_MAX} адресов` });
    } else if (urls.some((url) => !WEB_URL_PATTERN.test(url))) {
      context.addIssue({
        code: "custom",
        message: "Адрес вида https://app.example.com — без пути и параметров",
      });
    }
  }),
});

export type ProjectAppForm = z.infer<typeof projectAppSchema>;
