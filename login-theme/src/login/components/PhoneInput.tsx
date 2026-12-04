import { useEffect, useRef, useState } from "react";
import { getBranding } from "../branding";
import { DEFAULT_PHONE_SETTINGS, FALLBACK_COUNTRY, type PhoneSettings } from "../lib/countries";
import {
  type FieldContext,
  chooseCountry,
  fieldLogin,
  fieldText,
  initialField,
  isSingleDial,
  lengthProblem,
  selectableCountries,
  typeField,
} from "../lib/phone";

/** Настройки поля номера проекта: из ответа platform-branding, загруженного до показа; нет ответа — вся таблица, Россия. */
export const getPhoneSettings = (): PhoneSettings => getBranding()?.phone ?? DEFAULT_PHONE_SETTINGS;

/**
 * Клавиатура на телефоне. Поле «телефон или почта» — обычная клавиатура с буквами: на цифровой нельзя набрать «123kapefa@…»,
 * то есть перейти в режим почты. Поле только номера — цифровая; в режиме почты — с «@».
 */
function inputModeOf(kind: "phone" | "text", textAllowed: boolean): "text" | "numeric" | "email" {
  if (kind === "text") {
    return "email";
  }

  return textAllowed ? "text" : "numeric";
}

const box =
  "flex h-11 shrink-0 items-center gap-1.5 border border-border bg-background px-3 font-mono text-[15px]";

/**
 * Поле номера с отдельным выбором кода страны слева. Скрытое поле (name) уходит на сервер: номер — цифры с кодом страны,
 * почта — как набрана. textAllowed — «телефон или почта»: первый же символ не из номера превращает поле в почту (выбор страны
 * исчезает); без него поле только номера. Поле ввода — один и тот же элемент в обоих режимах: фокус при смене не теряется.
 */
export function PhoneInput({
  name,
  id,
  className,
  defaultValue,
  autoComplete,
  invalid,
  describedBy,
  countryLabel,
  lengthMessage,
  textAllowed,
  autoFocus = true,
}: {
  name: string;
  id: string;
  className: string;
  defaultValue: string;
  autoComplete: string;
  invalid: boolean;
  describedBy: string;
  /** Подпись выбора страны для программ чтения с экрана. */
  countryLabel: string;
  /** Текст ошибки «цифр не столько, сколько у номера страны» (диапазон, код). */
  lengthMessage: (range: string, dial: string) => string;
  textAllowed: boolean;
  autoFocus?: boolean;
}) {
  const settings = getPhoneSettings();
  const context: FieldContext = { settings, textAllowed };
  const [state, setState] = useState(() => initialField(defaultValue, context));
  const countries = selectableCountries(state, context);
  const single = isSingleDial(countries);
  const current = countries.find((c) => c.iso === state.iso) ?? countries[0] ?? FALLBACK_COUNTRY;
  // Длина номера проверяется при отправке формы и при уходе из поля, пока набирают — не ругаемся.
  const inputRef = useRef<HTMLInputElement>(null);
  const [checked, setChecked] = useState(false);
  const problem = lengthProblem(state);
  const hasProblem = problem !== null;
  const errorText = problem && checked ? lengthMessage(problem.range, problem.dial) : null;
  useEffect(() => {
    const form = inputRef.current?.form;
    if (!form) {
      return undefined;
    }

    const onSubmit = (event: SubmitEvent) => {
      if (hasProblem) {
        event.preventDefault();
        event.stopPropagation();
        setChecked(true);
        inputRef.current?.focus();
      }
    };
    form.addEventListener("submit", onSubmit);
    return () => form.removeEventListener("submit", onSubmit);
  }, [hasProblem]);

  return (
    <>
      <div className="flex items-stretch gap-2">
        <input type="hidden" name={name} value={fieldLogin(state)} />
        {state.kind === "phone" &&
          (single ? (
            <span id={`${id}-country`} className={`${box} text-muted-foreground`}>
              +{current.dial}
            </span>
          ) : (
            <div
              className={`${box} relative cursor-pointer focus-within:border-primary focus-within:shadow-hard`}
            >
              <span aria-hidden>+{current.dial}</span>
              <span aria-hidden className="text-[10px] text-muted-foreground">
                ▾
              </span>
              <select
                id={`${id}-country`}
                aria-label={countryLabel}
                value={current.iso}
                onChange={(event) => setState(chooseCountry(state, event.target.value))}
                className="absolute inset-0 size-full cursor-pointer opacity-0"
              >
                {countries.map((country) => (
                  <option key={country.iso} value={country.iso}>
                    {country.name} +{country.dial}
                  </option>
                ))}
              </select>
            </div>
          ))}
        <input
          id={id}
          ref={inputRef}
          className={`${className} min-w-0 flex-1`}
          value={fieldText(state)}
          onChange={(event) => {
            setChecked(false);
            setState(typeField(state, event.target.value, context));
          }}
          onBlur={() => setChecked(true)}
          type="text"
          inputMode={inputModeOf(state.kind, textAllowed)}
          autoFocus={autoFocus}
          autoComplete={autoComplete}
          aria-invalid={invalid || errorText !== null || undefined}
          aria-describedby={errorText ? `${id}-length` : invalid ? describedBy : undefined}
        />
      </div>
      {errorText && (
        <p id={`${id}-length`} role="alert" className="mt-1 text-sm text-danger">
          {errorText}
        </p>
      )}
    </>
  );
}
