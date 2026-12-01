import { z } from "zod";

/**
 * Адрес вебхука: https (http сервер принимает только если оператор разрешил его настройкой Events:AllowHttp). Допустим ли адрес по сети
 * (внутренние адреса, метаданные облака), проверяет сервер, и его отказ показывается уведомлением.
 */
export const subscriptionSchema = z.object({
  name: z.string().trim().min(1, "Нужно название").max(100, "Не больше 100 символов"),
  url: z
    .string()
    .trim()
    .min(1, "Нужен адрес")
    .max(2000, "Не больше 2000 символов")
    .regex(/^https?:\/\/\S+$/i, "Адрес вида https://сервис.example.com/события"),
  app: z.string().trim().max(255, "Не больше 255 символов"),
  eventTypes: z.array(z.string()),
});

export type SubscriptionForm = z.infer<typeof subscriptionSchema>;
