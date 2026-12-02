import { z } from "zod";
import { toPhoneLogin } from "@/shared/lib/phone";

/** Новый номер — настоящий (10–15 цифр) и повторён верно: ввод вслепую в окне подтверждения не пройдёт. */
export const changePhoneSchema = z
  .object({ phone: z.string(), confirm: z.string() })
  .superRefine((value, context) => {
    const login = toPhoneLogin(value.phone);
    if (login === null) {
      context.addIssue({
        code: "custom",
        path: ["phone"],
        message: "Введите номер: от 10 до 15 цифр, например +7 999 000-00-42",
      });
      return;
    }

    if (toPhoneLogin(value.confirm) !== login) {
      context.addIssue({ code: "custom", path: ["confirm"], message: "Номера не совпадают" });
    }
  });

export type ChangePhoneForm = z.infer<typeof changePhoneSchema>;
