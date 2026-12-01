import { z } from "zod";

/** Как на сервере: номер — 10–15 цифр (допустимы +, пробелы, скобки, дефис), почта — адрес с точкой в домене. */
export function isPhone(value: string): boolean {
  if (!/^[\d+\s\-()]+$/.test(value)) {
    return false;
  }

  const digits = value.replace(/\D/g, "").length;
  return digits >= 10 && digits <= 15;
}

export function isEmail(value: string): boolean {
  return /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(value);
}

export const invitationSchema = z
  .object({
    channel: z.enum(["email", "phone"]),
    address: z.string().trim().min(1, "Укажите почту или номер").max(255, "Не больше 255 символов"),
    roles: z.array(z.string()).min(1, "Выберите хотя бы одну роль"),
    days: z
      .string()
      .trim()
      .refine((value) => value === "" || /^\d+$/.test(value), "Целое число дней")
      .refine(
        (value) => value === "" || (Number(value) >= 1 && Number(value) <= 30),
        "От 1 до 30 дней",
      ),
  })
  .superRefine((value, context) => {
    const address = value.address.trim();
    if (address && !(value.channel === "email" ? isEmail(address) : isPhone(address))) {
      context.addIssue({
        code: "custom",
        path: ["address"],
        message: value.channel === "email" ? "Неверная почта" : "Неверный номер (10–15 цифр)",
      });
    }
  });

export type InvitationForm = z.infer<typeof invitationSchema>;
