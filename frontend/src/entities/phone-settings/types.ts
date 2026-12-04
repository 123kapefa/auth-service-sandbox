/** Страна поля номера. */
export interface PhoneCountry {
  /** ISO 3166-1 alpha-2. */
  code: string;
  name: string;
  /** Код набора без «+». */
  dial: string;
}

/** Поле номера проекта (GET /auth/admin/phone-settings). */
export interface PhoneSettings {
  /** Выбранная страна по умолчанию. */
  defaultCountry: string;
  /** Страны, номера которых принимает проект — это страны кодов (поле «Страны» в настройках кодов). */
  countries: PhoneCountry[];
  /** Вся таблица стран. */
  catalog: PhoneCountry[];
}
