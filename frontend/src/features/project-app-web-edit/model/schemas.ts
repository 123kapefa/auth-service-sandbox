import { z } from "zod";
import { parseWebUrls, WEB_URLS_MAX } from "@/entities/project-app";

const WEB_URL_PATTERN = /^https?:\/\/[^\s/?#*]+\/?$/i;

/** Адреса — по одному в строке: хотя бы один (приложение без адреса не войдёт), не больше пяти. */
export const webUrlsSchema = z.object({
  webUrls: z.string().superRefine((text, context) => {
    const urls = parseWebUrls(text);
    if (urls.length === 0) {
      context.addIssue({ code: "custom", message: "Нужен хотя бы один адрес" });
    } else if (urls.length > WEB_URLS_MAX) {
      context.addIssue({ code: "custom", message: `Не больше ${WEB_URLS_MAX} адресов` });
    } else if (urls.some((url) => !WEB_URL_PATTERN.test(url))) {
      context.addIssue({
        code: "custom",
        message: "Адрес вида https://app.example.com — без пути и параметров",
      });
    }
  }),
});

export type WebUrlsForm = z.infer<typeof webUrlsSchema>;
