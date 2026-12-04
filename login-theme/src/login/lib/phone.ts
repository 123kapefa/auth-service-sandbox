/**
 * Поле «Телефон или почта». Логин-телефон хранится цифрами без «+» (79990000001), а человек видит и вводит его
 * привычно: +7 (999) 000-00-01. Российский номер можно набрать как угодно — с 8, с 7 или 10 цифр без кода: в поле
 * появится +7 и маска. Окончательно номер приводит к логину сервер (8XXX → 7XXX, 10 цифр → 7XXX) — здесь только вид.
 */

/** Похоже на номер: только цифры, «+», пробелы, скобки и дефисы, и есть хотя бы одна цифра. */
const PHONE_LIKE = /^[+\d\s()-]*\d[+\d\s()-]*$/;

/** Цифры номера с кодом страны: 8XXXXXXXXXX и 10 цифр на 9 — российский номер с 7. */
function countryDigits(digits: string, typedPlus: boolean): string {
  if (!typedPlus && digits.startsWith("8")) {
    return `7${digits.slice(1)}`;
  }

  if (!typedPlus && digits.startsWith("9")) {
    return `7${digits}`;
  }

  return digits;
}

/** +7 (999) 000-00-01 — по мере набора; другие страны — «+» и цифры. */
function mask(digits: string): string {
  if (!digits.startsWith("7")) {
    return `+${digits}`;
  }

  const rest = digits.slice(1, 11);
  const parts = [rest.slice(0, 3), rest.slice(3, 6), rest.slice(6, 8), rest.slice(8, 10)];
  let out = "+7";
  if (parts[0]) {
    out += ` (${parts[0]}${parts[0].length === 3 ? ")" : ""}`;
  }

  if (parts[1]) {
    out += ` ${parts[1]}`;
  }

  if (parts[2]) {
    out += `-${parts[2]}`;
  }

  if (parts[3]) {
    out += `-${parts[3]}`;
  }

  return out;
}

/**
 * Как показать введённое: номер — с «+» и маской, почта и прочее — как есть, стёртый номер — пусто.
 * ambiguous — поле «телефон или почта»: по началу ввода нельзя понять, что это, поэтому маска включается только когда намерение ясно:
 * набрали «+» или начали с 7, 8 или 9 (российский номер). Цифры с другой цифры (1–6, 0) не трогаем — это может быть почта
 * (123kapefa@gmail.com) или номер другой страны, который набирают с «+».
 */
export function formatLogin(value: string, ambiguous = false): string {
  if (!PHONE_LIKE.test(value)) {
    return value === "+" ? (ambiguous ? "+" : "") : value;
  }

  const typedPlus = value.trimStart().startsWith("+");
  const digits = value.replace(/\D/g, "");
  if (ambiguous && !typedPlus && !/^[789]/.test(digits)) {
    return value;
  }

  return digits ? mask(countryDigits(digits, typedPlus)) : "";
}

/** Что отправить серверу: номер — только цифры (с кодом страны), почта и прочее — как есть. */
export function toLogin(value: string): string {
  if (!PHONE_LIKE.test(value)) {
    return value;
  }

  return countryDigits(value.replace(/\D/g, ""), value.trimStart().startsWith("+"));
}

/**
 * Новое значение поля после правки. Стёрли знак маски (скобку, пробел, дефис) — стирается и цифра перед ним, иначе
 * маска вернула бы знак на место и Backspace «застревал».
 */
export function nextLogin(previous: string, typed: string, ambiguous = false): string {
  const digits = (value: string) => value.replace(/\D/g, "");
  const erasedOnlyMask =
    typed.length < previous.length &&
    PHONE_LIKE.test(previous) &&
    digits(typed) === digits(previous);
  return formatLogin(erasedOnlyMask ? typed.replace(/\d(?=\D*$)/, "") : typed, ambiguous);
}

/** Поле «телефон или почта»: что видно (value) и что человек реально набрал (raw — без «+7» и скобок, добавленных маской). */
export interface LoginFieldState {
  value: string;
  raw: string;
}

export function initialLoginField(defaultValue: string): LoginFieldState {
  const value = formatLogin(defaultValue, true);
  return { value, raw: value };
}

/**
 * Правка поля «телефон или почта». Пока набор похож на номер — маска (см. formatLogin). Появилась буква или «@» — это почта:
 * возвращаем то, что человек набирал на самом деле, а не то, что дорисовала маска («+7 (9» + «a» → «9a», а не «+7 (9a»).
 */
export function typeLogin(previous: LoginFieldState, typed: string): LoginFieldState {
  const appended = typed.length > previous.value.length && typed.startsWith(previous.value);
  const decorated = previous.raw !== previous.value;
  if (!PHONE_LIKE.test(typed) && typed !== "+" && typed !== "") {
    if (decorated && appended) {
      const raw = previous.raw + typed.slice(previous.value.length);
      return { value: raw, raw };
    }

    return { value: typed, raw: typed };
  }

  const value = nextLogin(previous.value, typed, true);
  if (value === "") {
    return { value: "", raw: "" };
  }

  if (appended) {
    return { value, raw: previous.raw + typed.slice(previous.value.length) };
  }

  if (typed.length < previous.value.length && decorated) {
    return { value, raw: previous.raw.slice(0, -1) };
  }

  return { value, raw: value };
}
