import { describe, expect, it } from "vitest";
import {
  DEFAULT_PHONE_SETTINGS,
  PHONE_COUNTRIES,
  fingerprint,
  parsePhoneSettings,
} from "../countries";

describe("таблица стран", () => {
  // Та же строка — в PhoneCountriesTest.java плагина и PhoneCountriesTests.cs сервиса: три копии не должны разойтись.
  it("совпадает с таблицей плагина и сервиса", () => {
    expect(fingerprint()).toBe(
      "RU|Россия|7|10-10|(###) ###-##-##|trunk;BY|Беларусь|375|9-9|(##) ###-##-##|-;" +
        "KZ|Казахстан|7|10-10|(###) ###-##-##|trunk;UA|Украина|380|9-9|(##) ###-##-##|-;" +
        "AM|Армения|374|8-8|(##) ###-###|-;UZ|Узбекистан|998|9-9|(##) ###-##-##|-;" +
        "GE|Грузия|995|9-9|(###) ##-##-##|-;AZ|Азербайджан|994|9-9|(##) ###-##-##|-;" +
        "KG|Киргизия|996|9-9|(###) ###-###|-;MD|Молдова|373|8-8|(##) ###-###|-;" +
        "TR|Турция|90|10-10|(###) ###-##-##|-;AE|ОАЭ|971|9-9|(##) ###-####|-;" +
        "DE|Германия|49|10-11|(###) ####-####|-;US|США|1|10-10|(###) ###-####|-",
    );
  });

  it("маска вмещает самую длинную национальную часть, коды не начинаются друг с друга (кроме общей семёрки)", () => {
    for (const a of PHONE_COUNTRIES) {
      expect([...a.mask].filter((symbol) => symbol === "#")).toHaveLength(a.max);
      for (const b of PHONE_COUNTRIES) {
        if (a.dial !== b.dial) {
          expect(a.dial.startsWith(b.dial)).toBe(false);
        }
      }
    }
  });
});

describe("настройки поля номера из ответа плагина", () => {
  it("нет ответа или мусор — вся таблица, Россия: как раньше", () => {
    expect(parsePhoneSettings(undefined)).toEqual(DEFAULT_PHONE_SETTINGS);
    expect(parsePhoneSettings("x")).toEqual(DEFAULT_PHONE_SETTINGS);
    expect(DEFAULT_PHONE_SETTINGS.defaultCountry).toBe("RU");
    expect(DEFAULT_PHONE_SETTINGS.countries).toHaveLength(PHONE_COUNTRIES.length);
  });

  it("список и страна по умолчанию берутся из ответа; неизвестные страны отбрасываются", () => {
    expect(parsePhoneSettings({ defaultCountry: "BY", countries: ["RU", "BY", "XX"] })).toEqual({
      defaultCountry: "BY",
      countries: ["RU", "BY"],
    });
  });

  it("страна по умолчанию вне списка — первая из списка; пустой список — вся таблица", () => {
    expect(
      parsePhoneSettings({ defaultCountry: "US", countries: ["BY", "UA"] }).defaultCountry,
    ).toBe("BY");
    expect(parsePhoneSettings({ defaultCountry: "BY", countries: [] }).countries).toHaveLength(
      PHONE_COUNTRIES.length,
    );
  });
});
