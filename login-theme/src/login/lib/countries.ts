/**
 * Таблица стран поля номера — одна из трёх копий (плагин: PhoneCountries.java, сервис: PhoneCountries.cs); `fingerprint()`
 * одинаков во всех трёх, это проверяют их тесты. Менять — везде сразу.
 */
export interface PhoneCountry {
  /** ISO 3166-1 alpha-2. */
  iso: string;
  /** Название по-русски. */
  name: string;
  /** Код набора без «+». */
  dial: string;
  /** Длина национальной части (без кода страны и ведущего 8). */
  min: number;
  max: number;
  /** «#» — цифра, остальное — как есть. */
  mask: string;
  /** Ведущие 7 и 8 национальной части отбрасываются: привычка «8 999…». */
  trunk: boolean;
}

export const DEFAULT_COUNTRY = "RU";

const country = (
  iso: string,
  name: string,
  dial: string,
  min: number,
  max: number,
  mask: string,
  trunk = false,
): PhoneCountry => ({ iso, name, dial, min, max, mask, trunk });

/** Россия — страна по умолчанию и запасная, когда страну найти не удалось. */
export const FALLBACK_COUNTRY = country("RU", "Россия", "7", 10, 10, "(###) ###-##-##", true);

export const PHONE_COUNTRIES: readonly PhoneCountry[] = [
  FALLBACK_COUNTRY,
  country("BY", "Беларусь", "375", 9, 9, "(##) ###-##-##"),
  country("KZ", "Казахстан", "7", 10, 10, "(###) ###-##-##", true),
  country("UA", "Украина", "380", 9, 9, "(##) ###-##-##"),
  country("AM", "Армения", "374", 8, 8, "(##) ###-###"),
  country("UZ", "Узбекистан", "998", 9, 9, "(##) ###-##-##"),
  country("GE", "Грузия", "995", 9, 9, "(###) ##-##-##"),
  country("AZ", "Азербайджан", "994", 9, 9, "(##) ###-##-##"),
  country("KG", "Киргизия", "996", 9, 9, "(###) ###-###"),
  country("MD", "Молдова", "373", 8, 8, "(##) ###-###"),
  country("TR", "Турция", "90", 10, 10, "(###) ###-##-##"),
  country("AE", "ОАЭ", "971", 9, 9, "(##) ###-####"),
  country("DE", "Германия", "49", 10, 11, "(###) ####-####"),
  country("US", "США", "1", 10, 10, "(###) ###-####"),
];

export function countryByIso(iso: string | undefined): PhoneCountry | undefined {
  return PHONE_COUNTRIES.find((candidate) => candidate.iso === iso);
}

/** Вся таблица одной строкой: сверяется тестами трёх копий. */
export function fingerprint(): string {
  return PHONE_COUNTRIES.map((c) =>
    [c.iso, c.name, c.dial, `${c.min}-${c.max}`, c.mask, c.trunk ? "trunk" : "-"].join("|"),
  ).join(";");
}

/** Страны, которые проект принимает, и та, что стоит по умолчанию (ответ platform-branding, поле phone). */
export interface PhoneSettings {
  defaultCountry: string;
  countries: readonly string[];
}

/** Без настроек (нет плагина, нет ответа): вся таблица, Россия по умолчанию — поведение «как раньше». */
export const DEFAULT_PHONE_SETTINGS: PhoneSettings = {
  defaultCountry: DEFAULT_COUNTRY,
  countries: PHONE_COUNTRIES.map((c) => c.iso),
};

/** Ответ плагина → настройки: неизвестные страны отбрасываются, пусто — вся таблица, страна по умолчанию — из разрешённых. */
export function parsePhoneSettings(raw: unknown): PhoneSettings {
  const body = (raw ?? {}) as { defaultCountry?: unknown; countries?: unknown };
  const listed = Array.isArray(body.countries)
    ? PHONE_COUNTRIES.filter((c) => (body.countries as unknown[]).includes(c.iso)).map((c) => c.iso)
    : [];
  const countries = listed.length > 0 ? listed : DEFAULT_PHONE_SETTINGS.countries;
  const wanted = typeof body.defaultCountry === "string" ? body.defaultCountry : DEFAULT_COUNTRY;
  return {
    defaultCountry: countries.includes(wanted) ? wanted : (countries[0] ?? DEFAULT_COUNTRY),
    countries,
  };
}
