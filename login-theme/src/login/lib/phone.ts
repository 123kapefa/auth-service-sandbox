import {
  DEFAULT_PHONE_SETTINGS,
  FALLBACK_COUNTRY,
  PHONE_COUNTRIES,
  type PhoneCountry,
  type PhoneSettings,
  countryByIso,
} from "./countries";

/**
 * Поле «Телефон или почта». Код страны — отдельный выбор слева от поля, номер форматируется сразу при вводе (страна
 * известна точно). Режим определяет сам ввод: пока набраны только символы номера (цифры, пробел, скобки, дефис, «+») —
 * это номер; первый же другой символ (буква, «@», точка…) — почта: выбор страны исчезает, остаётся всё, что человек набирал
 * (без кода страны), и дальше поле обычное. Стёрли всё — снова номер. Логин-телефон хранится цифрами с кодом страны
 * (79990000001): так уходит на сервер; почта — как набрана.
 */

/** Только символы номера. */
const PHONE_CHARS = /^[\d\s()+-]*$/;
/** Похоже на номер: символы номера и хотя бы одна цифра. */
const PHONE_LIKE = /^[+\d\s()-]*\d[+\d\s()-]*$/;

const digitsOf = (value: string) => value.replace(/\D/g, "");

/** Состояние поля. */
export type FieldState =
  | {
      kind: "phone";
      iso: string;
      /** Национальная часть: цифры без кода страны. */
      digits: string;
      /** Что набрано в режиме номера (с ведущей 8 и прочим): станет текстом, если дальше пойдёт почта. */
      raw: string;
      /** Начало международного номера «+37…», пока код страны не набран целиком; иначе пусто. */
      pending: string;
    }
  | { kind: "text"; text: string; iso: string };

/** Как показывается поле и что допустимо в этом месте. */
export interface FieldContext {
  settings: PhoneSettings;
  /** Можно ли почту (и номер вне таблицы): нет — поле только номера (смена номера). */
  textAllowed: boolean;
}

const allowedCountries = (settings: PhoneSettings): PhoneCountry[] =>
  PHONE_COUNTRIES.filter((c) => settings.countries.includes(c.iso));

/** Страны для выбора: разрешённые проектом и (если в поле номер не из них, например вход по старому логину) текущая. */
export function selectableCountries(state: FieldState, context: FieldContext): PhoneCountry[] {
  const list = allowedCountries(context.settings);
  const current = countryByIso(state.iso);
  return current && !list.includes(current) && context.textAllowed ? [...list, current] : list;
}

/** Выбрана одна страна (точнее — один код набора): вместо списка — неизменяемая плашка «+7». */
export const isSingleDial = (countries: readonly PhoneCountry[]) =>
  new Set(countries.map((c) => c.dial)).size === 1;

/** Национальная часть по маске страны: по мере набора, скобка закрывается сразу, остальные знаки — перед следующей цифрой. */
export function formatNational(country: PhoneCountry, digits: string): string {
  let out = "";
  let index = 0;
  let pending = "";
  for (const symbol of country.mask) {
    if (symbol !== "#") {
      pending += symbol;
    } else if (index < digits.length) {
      out += pending + digits[index];
      pending = "";
      index += 1;
    } else {
      break;
    }
  }

  // Закрывающая скобка появляется сразу, как заполнена группа: «(999)».
  if (out !== "" && index === digits.length && pending.startsWith(")")) {
    return `${out})`;
  }

  // Цифр больше, чем в маске (набрали и 8, и номер целиком): остаток виден как набран — отправка формы скажет, что номер длиннее.
  return index < digits.length ? `${out}${digits.slice(index)}` : out;
}

/** Текст в поле. */
export function fieldText(state: FieldState): string {
  if (state.kind === "text") {
    return state.text;
  }

  if (state.pending !== "") {
    return state.pending;
  }

  const country = countryByIso(state.iso) ?? FALLBACK_COUNTRY;
  return formatNational(country, state.digits);
}

/** Что уходит на сервер (скрытое поле): номер — цифры с кодом страны, почта — как набрана. */
export function fieldLogin(state: FieldState): string {
  if (state.kind === "text") {
    return state.text;
  }

  if (state.pending !== "") {
    return state.pending;
  }

  const country = countryByIso(state.iso) ?? FALLBACK_COUNTRY;
  return state.digits === "" ? "" : `${country.dial}${state.digits}`;
}

const emptyPhone = (iso: string): FieldState => ({
  kind: "phone",
  iso,
  digits: "",
  raw: "",
  pending: "",
});

/** Страна по началу цифр с кодом (коды набора не начинаются друг с друга); у общего «7» — приоритет у выбранной, затем у страны по умолчанию. */
function countryByDigits(
  digits: string,
  pool: readonly PhoneCountry[],
  prefer: readonly string[],
): PhoneCountry | undefined {
  const matches = pool.filter((c) => digits.startsWith(c.dial));
  for (const iso of prefer) {
    const found = matches.find((c) => c.iso === iso);
    if (found) {
      return found;
    }
  }

  return matches[0];
}

/** Цифры после «+» — начало кода какой-то страны, но не весь код: ждём следующих цифр. */
const isDialStart = (digits: string, pool: readonly PhoneCountry[]) =>
  digits.length === 0 ||
  pool.some((c) => c.dial.startsWith(digits) && c.dial.length > digits.length);

/** Страны для разбора номера с «+»: у поля почты/логина — вся таблица (вход по старым номерам), у поля номера — разрешённые. */
const dialPool = (context: FieldContext): PhoneCountry[] => {
  const allowed = allowedCountries(context.settings);
  return context.textAllowed
    ? [...allowed, ...PHONE_COUNTRIES.filter((c) => !allowed.includes(c))]
    : allowed;
};

/** Больше цифр, чем у номера любой страны, не набираем; лишние до этого предела остаются в поле — ошибку длины показывает отправка формы. */
const MAX_DIGITS = 15;
const clip = (_country: PhoneCountry, digits: string) => digits.slice(0, MAX_DIGITS);

/**
 * Номер вставлен целиком (без «+», длиннее национальной части страны): «7999…», «375291234567» — страна по самому длинному
 * совпадающему коду из разрешённых, остальное — национальная часть. Нет совпадения — как национальная, обрезанная до длины.
 */
function fromPasted(
  country: PhoneCountry,
  digits: string,
  context: FieldContext,
): { country: PhoneCountry; digits: string } {
  if (digits.length <= country.max) {
    return { country, digits };
  }

  const found = countryByDigits(digits, allowedCountries(context.settings), [
    country.iso,
    context.settings.defaultCountry,
  ]);
  if (found) {
    const national = digits.slice(found.dial.length);
    if (national.length >= found.min && national.length <= found.max) {
      return { country: found, digits: national };
    }
  }

  return { country, digits };
}

/** Поле при открытии страницы: «79990000001», «+7 (999)…», почта или пусто (страна по умолчанию). */
export function initialField(defaultValue: string, context: FieldContext): FieldState {
  const defaultIso = context.settings.defaultCountry;
  const value = defaultValue.trim();
  if (value === "") {
    return emptyPhone(defaultIso);
  }

  if (PHONE_LIKE.test(value)) {
    const plus = value.startsWith("+");
    let digits = digitsOf(value);
    const defaults = countryByIso(defaultIso) ?? FALLBACK_COUNTRY;
    // Российские привычки логинов: «8999…» и 10 цифр — это +7.
    if (!plus && digits.length === 11 && digits.startsWith("8") && defaults.trunk) {
      digits = `${defaults.dial}${digits.slice(1)}`;
    } else if (!plus && digits.length >= defaults.min && digits.length <= defaults.max) {
      digits = `${defaults.dial}${digits}`;
    }

    const found = countryByDigits(digits, dialPool(context), [defaultIso]);
    const national = found ? digits.slice(found.dial.length) : "";
    if (found && national.length <= found.max && (plus || national.length >= found.min)) {
      return { kind: "phone", iso: found.iso, digits: national, raw: national, pending: "" };
    }
  }

  return context.textAllowed
    ? { kind: "text", text: defaultValue, iso: defaultIso }
    : emptyPhone(defaultIso);
}

/**
 * Правка поля: что стало в поле (typed) после ввода, вставки или стирания. Номер — разбор по стране; не символ номера —
 * почта; пусто — снова номер.
 */
export function typeField(previous: FieldState, typed: string, context: FieldContext): FieldState {
  if (previous.kind === "text") {
    return typed === "" ? emptyPhone(previous.iso) : { ...previous, text: typed };
  }

  const shown = fieldText(previous);
  const appended = typed.length > shown.length && typed.startsWith(shown);
  const suffix = appended ? typed.slice(shown.length) : "";
  // Что человек набирал в режиме номера: дописали — добавляем, иначе (вставка, правка в середине) — всё, что в поле.
  const rawAfter = appended ? previous.raw + suffix : typed;

  let value = typed;
  if (!PHONE_CHARS.test(value)) {
    if (context.textAllowed) {
      return { kind: "text", text: rawAfter, iso: previous.iso };
    }

    // Поле только номера: лишние символы просто не попадают в поле.
    value = value.replace(/[^\d\s()+-]/g, "");
  }

  if (value === "") {
    return emptyPhone(previous.iso);
  }

  const country = countryByIso(previous.iso) ?? FALLBACK_COUNTRY;
  if (value.trimStart().startsWith("+")) {
    return typeInternational(previous, value, rawAfter, context);
  }

  const typedDigits = digitsOf(value);
  let digits: string;
  let target = country;
  if (value.length < shown.length) {
    // Стёрли. Только знак маски («)», пробел, дефис) — стирается и цифра перед ним, иначе маска вернёт знак на место.
    digits = typedDigits === previous.digits ? previous.digits.slice(0, -1) : typedDigits;
  } else if (appended && previous.digits.length > 0) {
    digits = previous.digits + digitsOf(suffix);
  } else if (appended && digitsOf(suffix).length === 1) {
    digits = digitsOf(suffix);
  } else {
    ({ country: target, digits } = fromPasted(country, typedDigits, context));
  }

  const kept = clip(target, digits);
  return {
    kind: "phone",
    iso: target.iso,
    digits: kept,
    // Стёрли — «набранное» это уже просто цифры в поле: знаки маски в почту не переносим.
    raw: value.length < shown.length ? kept : rawAfter,
    pending: "",
  };
}

/** Ввод с «+»: код страны набирают или вставляют целиком. */
function typeInternational(
  previous: FieldState,
  value: string,
  raw: string,
  context: FieldContext,
): FieldState {
  const digits = digitsOf(value);
  const pool = dialPool(context);
  const found = countryByDigits(digits, pool, [previous.iso, context.settings.defaultCountry]);
  if (found) {
    const national = digits.slice(found.dial.length);
    return {
      kind: "phone",
      iso: found.iso,
      digits: clip(found, national),
      raw: national,
      pending: "",
    };
  }

  if (isDialStart(digits, pool)) {
    return { kind: "phone", iso: previous.iso, digits: "", raw, pending: value.trim() };
  }

  // Код не из таблицы («+44…»): вход по такому номеру остаётся — как текст; у поля только номера — не принимается.
  return context.textAllowed ? { kind: "text", text: value, iso: previous.iso } : previous;
}

/** Выбрали другую страну в списке: национальная часть остаётся, обрезается до длины новой. */
export function chooseCountry(previous: FieldState, iso: string): FieldState {
  const country = countryByIso(iso);
  if (!country || previous.kind !== "phone") {
    return previous;
  }

  return { ...previous, iso, digits: clip(country, previous.digits), pending: "" };
}

/**
 * Номер как показать в тексте (рамка «Изменить», подсказка «Отправили SMS на …»): «+7 (999) 000-00-01»; всё, что не номер
 * (почта), — как есть. Принимает и «79990000001», и «+79990000001», и «8 999…»; номер страны вне таблицы — «+» и цифры.
 */
export function formatLogin(value: string): string {
  if (!PHONE_LIKE.test(value)) {
    return value === "+" ? "" : value;
  }

  let digits = digitsOf(value);
  if (!value.trimStart().startsWith("+")) {
    if (digits.length === 11 && digits.startsWith("8")) {
      digits = `7${digits.slice(1)}`;
    } else if (digits.length === 10) {
      digits = `7${digits}`;
    }
  }

  const country = countryByDigits(digits, PHONE_COUNTRIES, []);
  if (!country) {
    return digits === "" ? "" : `+${digits}`;
  }

  const national = formatNational(
    country,
    digits.slice(country.dial.length, country.dial.length + country.max),
  );
  return national === "" ? `+${country.dial}` : `+${country.dial} ${national}`;
}

export { DEFAULT_PHONE_SETTINGS };

/**
 * Длина введённого номера не подходит стране (цифр меньше или больше, чем у номера этой страны): текст-диапазон («10» или «9–10») и код.
 * null — всё в порядке, поле пустое или это почта (почту проверяет сервер).
 */
export function lengthProblem(state: FieldState): { range: string; dial: string } | null {
  if (state.kind !== "phone" || state.pending !== "" || state.digits === "") {
    return null;
  }

  const country = countryByIso(state.iso) ?? FALLBACK_COUNTRY;
  if (state.digits.length >= country.min && state.digits.length <= country.max) {
    return null;
  }

  const range = country.min === country.max ? `${country.min}` : `${country.min}–${country.max}`;
  return { range, dial: country.dial };
}
