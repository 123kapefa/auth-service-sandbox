import { PhoneInput } from "./PhoneInput";

/**
 * Поле «Телефон или почта»: код страны — отдельный выбор слева, номер форматируется сразу при вводе; первый же символ не из
 * номера (буква, «@»…) превращает поле в почту. На сервер уходит скрытое поле username: номер — цифрами с кодом страны,
 * почта — как набрана. Нужно везде, где Keycloak ищет пользователя по логину: Keycloak не узнает «8 999 000-00-01», а логин
 * хранится цифрами.
 */
export function LoginInput({
  className,
  defaultValue,
  autoComplete,
  invalid,
  describedBy,
  countryLabel,
  lengthMessage,
}: {
  className: string;
  defaultValue: string;
  autoComplete: string;
  invalid: boolean;
  describedBy: string;
  countryLabel: string;
  lengthMessage: (range: string, dial: string) => string;
}) {
  return (
    <PhoneInput
      name="username"
      id="username"
      className={className}
      defaultValue={defaultValue}
      autoComplete={autoComplete}
      invalid={invalid}
      describedBy={describedBy}
      countryLabel={countryLabel}
      lengthMessage={lengthMessage}
      textAllowed
    />
  );
}
