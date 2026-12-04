import { describe, expect, it } from "vitest";
import {
  DEFAULT_PHONE_SETTINGS,
  PHONE_COUNTRIES,
  type PhoneSettings,
  countryByIso,
} from "../countries";
import {
  type FieldContext,
  type FieldState,
  chooseCountry,
  fieldLogin,
  lengthProblem,
  fieldText,
  formatLogin,
  formatNational,
  initialField,
  isSingleDial,
  selectableCountries,
  typeField,
} from "../phone";

/** Страна из таблицы (тест падает, если её там нет). */
const country = (iso: string) => {
  const found = countryByIso(iso);
  if (!found) {
    throw new Error(`Нет страны ${iso}`);
  }

  return found;
};

const login = (settings: PhoneSettings = DEFAULT_PHONE_SETTINGS): FieldContext => ({
  settings,
  textAllowed: true,
});
const phoneOnly: FieldContext = { settings: DEFAULT_PHONE_SETTINGS, textAllowed: false };

/** Набор по одному символу, как с клавиатуры. */
const type = (keys: string, context = login(), from?: FieldState) => {
  let state = from ?? initialField("", context);
  for (const key of keys) {
    state = typeField(state, fieldText(state) + key, context);
  }
  return state;
};

/** Вставка целиком в поле, где уже что-то есть (или пусто). */
const paste = (text: string, context = login(), from?: FieldState) =>
  typeField(from ?? initialField("", context), text, context);

describe("маска по стране", () => {
  const ru = country("RU");

  it("российский номер — по мере набора", () => {
    expect(formatNational(ru, "")).toBe("");
    expect(formatNational(ru, "9")).toBe("(9");
    expect(formatNational(ru, "999")).toBe("(999)");
    expect(formatNational(ru, "9990")).toBe("(999) 0");
    expect(formatNational(ru, "9990000")).toBe("(999) 000-0");
    expect(formatNational(ru, "9990000001")).toBe("(999) 000-00-01");
    // Лишние цифры не скрываются: видно, что номер длиннее нужного.
    expect(formatNational(ru, "99900000019999")).toBe("(999) 000-00-019999");
  });

  it("у каждой страны полный номер заполняет маску целиком", () => {
    for (const entry of PHONE_COUNTRIES) {
      const digits = "1234567890123".slice(0, entry.max);
      const text = formatNational(entry, digits);
      expect(text.replace(/\D/g, "")).toBe(digits);
    }
    expect(formatNational(country("BY"), "291234567")).toBe("(29) 123-45-67");
    expect(formatNational(country("AM"), "91234567")).toBe("(91) 234-567");
    expect(formatNational(country("DE"), "15112345678")).toBe("(151) 1234-5678");
    expect(formatNational(country("US"), "2025550123")).toBe("(202) 555-0123");
  });
});

describe("номер: страна выбрана отдельно, цифры форматируются сразу", () => {
  it("набираем 9990000001 — маска растёт, на сервер — цифры с кодом страны", () => {
    const state = type("9990000001");
    expect(state.kind).toBe("phone");
    expect(fieldText(state)).toBe("(999) 000-00-01");
    expect(fieldLogin(state)).toBe("79990000001");
  });

  it("ничего не отбрасывается: 8 или 7 в начале — обычные цифры, номер длиннее нужного виден как набран и не принимается", () => {
    expect(fieldText(type("8"))).toBe("(8");
    expect(fieldText(type("89990000001"))).toBe("(899) 900-00-001");
    expect(fieldLogin(type("89990000001"))).toBe("789990000001");
    expect(lengthProblem(type("89990000001"))).toEqual({ range: "10", dial: "7" });
    expect(lengthProblem(type("79990000001"))).toEqual({ range: "10", dial: "7" });
    expect(lengthProblem(type("9990000001"))).toBeNull();
  });

  it("номер короче нужного тоже не принимается; пустое и почта — без ошибки длины", () => {
    expect(lengthProblem(type("99900"))).toEqual({ range: "10", dial: "7" });
    expect(lengthProblem(type(""))).toBeNull();
    expect(lengthProblem(type("123kapefa@gmail.com"))).toBeNull();
  });

  it("лишние цифры остаются в поле (до 15), ошибку длины покажет отправка", () => {
    expect(fieldLogin(type("999000000199"))).toBe("7999000000199");
    expect(lengthProblem(type("999000000199"))).not.toBeNull();
    expect(fieldLogin(type("9".repeat(20))).length).toBe(1 + 15);
  });

  it("Казахстан: тот же код +7, цифры не трогаем", () => {
    const kz = chooseCountry(initialField("", login()), "KZ");
    expect(fieldLogin(type("7011234567", login(), kz))).toBe("77011234567");
    expect(lengthProblem(type("87011234567", login(), kz))).toEqual({ range: "10", dial: "7" });
  });

  it("другая страна — свой код и своя маска", () => {
    const by = chooseCountry(initialField("", login()), "BY");
    const state = type("291234567", login(), by);
    expect(fieldText(state)).toBe("(29) 123-45-67");
    expect(fieldLogin(state)).toBe("375291234567");
  });

  it("у страны без ведущей 8 цифра 8 — обычная цифра", () => {
    const de = chooseCountry(initialField("", login()), "DE");
    expect(fieldLogin(type("8123456789", login(), de))).toBe("498123456789");
  });

  it("стираем: знак маски стирается вместе с цифрой перед ним", () => {
    const state = type("999");
    expect(fieldText(state)).toBe("(999)");
    const erased = typeField(state, "(999", login());
    expect(fieldText(erased)).toBe("(99");
    const mid = type("9990000");
    expect(fieldText(typeField(mid, "(999) 000-", login()))).toBe("(999) 000");
  });

  it("смена страны оставляет цифры как есть; не подходят по длине — ошибка при отправке", () => {
    const state = type("9990000001");
    const by = chooseCountry(state, "BY");
    expect(fieldLogin(by)).toBe("3759990000001");
    expect(fieldText(by)).toBe("(99) 900-00-001");
    expect(lengthProblem(by)).toEqual({ range: "9", dial: "375" });
  });
});

describe("вставка целого номера", () => {
  it("«+7 999…»", () => {
    const state = paste("+7 (999) 000-00-01");
    expect(fieldText(state)).toBe("(999) 000-00-01");
    expect(fieldLogin(state)).toBe("79990000001");
  });

  it("«7999…» с кодом страны вставлен целиком — страна определяется по коду; «8 999…» — не угадываем", () => {
    expect(fieldLogin(paste("79990000001"))).toBe("79990000001");
    expect(fieldLogin(paste("9990000001"))).toBe("79990000001");
    expect(lengthProblem(paste("8 999 000 00 01"))).toEqual({ range: "10", dial: "7" });
    expect(fieldLogin(paste("8005553535"))).toBe("78005553535");
  });

  it("«+375 29…» — страна определяется по коду", () => {
    const state = paste("+375 29 123-45-67");
    expect(state).toMatchObject({ kind: "phone", iso: "BY" });
    expect(fieldLogin(state)).toBe("375291234567");
    expect(fieldText(state)).toBe("(29) 123-45-67");
  });

  it("без «+», но длиннее номера страны: «375291234567»", () => {
    const state = paste("375291234567");
    expect(state).toMatchObject({ iso: "BY" });
    expect(fieldLogin(state)).toBe("375291234567");
  });

  it("страны вне разрешённых: по коду берётся только разрешённая (без «+»), иначе — по умолчанию", () => {
    const only = login({ defaultCountry: "RU", countries: ["RU", "KZ"] });
    expect(paste("375291234567", only)).toMatchObject({ iso: "RU" });
  });

  it("код набирают по одной цифре: «+», «+3», «+37», «+375»", () => {
    let state = initialField("", login());
    state = typeField(state, "+", login());
    expect(fieldText(state)).toBe("+");
    state = typeField(state, "+3", login());
    state = typeField(state, "+37", login());
    expect(state).toMatchObject({ kind: "phone", pending: "+37", iso: "RU" });
    state = typeField(state, "+375", login());
    expect(state).toMatchObject({ kind: "phone", iso: "BY", pending: "", digits: "" });
    expect(fieldText(state)).toBe("");
    state = typeField(state, "2", login());
    expect(fieldText(state)).toBe("(2");
  });

  it("«+7» — страна выбранная (Казахстан остаётся Казахстаном)", () => {
    const kz = chooseCountry(initialField("", login()), "KZ");
    expect(paste("+7 701 123-45-67", login(), kz)).toMatchObject({ iso: "KZ" });
    expect(paste("+7 701 123-45-67")).toMatchObject({ iso: "RU" });
  });

  it("код не из таблицы («+44…»): вход по такому логину остаётся — как текст; у поля только номера не принимается", () => {
    const state = paste("+44 20 7946 0958");
    expect(state).toMatchObject({ kind: "text", text: "+44 20 7946 0958" });
    expect(fieldLogin(state)).toBe("+44 20 7946 0958");
    expect(fieldText(paste("+44 20 7946 0958", phoneOnly))).toBe("");
  });
});

describe("почта: первый же символ вне номера", () => {
  it("почта с цифры: ни «+», ни кода страны, всё как набрано", () => {
    const state = type("123kapefa@gmail.com");
    expect(state).toEqual({ kind: "text", text: "123kapefa@gmail.com", iso: "RU" });
    expect(fieldLogin(state)).toBe("123kapefa@gmail.com");
  });

  it("почта с 9 и с 8: после буквы возвращается то, что набрали, а не маска", () => {
    expect(fieldText(type("9abc@mail.ru"))).toBe("9abc@mail.ru");
    expect(fieldText(type("89kapefa@mail.ru"))).toBe("89kapefa@mail.ru");
    expect(fieldLogin(type("7abc@mail.ru"))).toBe("7abc@mail.ru");
  });

  it("почта с буквы и «@»/точки как первого символа", () => {
    expect(fieldText(type("ivan@mail.ru"))).toBe("ivan@mail.ru");
    expect(fieldText(type("@"))).toBe("@");
    expect(fieldText(type("."))).toBe(".");
  });

  it("почта вставкой целиком", () => {
    expect(fieldText(paste("123kapefa@gmail.com"))).toBe("123kapefa@gmail.com");
  });

  it("стёрли всё — снова режим номера, с той же страной", () => {
    const by = chooseCountry(initialField("", login()), "BY");
    let state = type("12a", login(), by);
    expect(state.kind).toBe("text");
    state = typeField(state, "12", login());
    expect(state.kind).toBe("text"); // стёрли не всё
    state = typeField(state, "", login());
    expect(state).toMatchObject({ kind: "phone", iso: "BY", digits: "" });
    state = type("29", login(), state);
    expect(fieldLogin(state)).toBe("37529");
  });

  it("у поля только номера буквы просто не попадают в поле", () => {
    const state = type("9a9b9", phoneOnly);
    expect(state.kind).toBe("phone");
    expect(fieldText(state)).toBe("(999)");
  });
});

describe("страна и плашка", () => {
  it("вся таблица разрешена — список из всех стран", () => {
    const state = initialField("", login());
    expect(selectableCountries(state, login())).toHaveLength(PHONE_COUNTRIES.length);
  });

  it("одна страна (или несколько с одним кодом, как Россия и Казахстан) — плашка", () => {
    const one = login({ defaultCountry: "BY", countries: ["BY"] });
    const state = initialField("", one);
    expect(state).toMatchObject({ iso: "BY" });
    expect(isSingleDial(selectableCountries(state, one))).toBe(true);
    const seven = login({ defaultCountry: "RU", countries: ["RU", "KZ"] });
    expect(isSingleDial(selectableCountries(initialField("", seven), seven))).toBe(true);
    const two = login({ defaultCountry: "RU", countries: ["RU", "BY"] });
    expect(isSingleDial(selectableCountries(initialField("", two), two))).toBe(false);
  });

  it("страна по умолчанию — из настроек проекта", () => {
    const settings = { defaultCountry: "KZ", countries: ["RU", "KZ", "BY"] };
    expect(initialField("", login(settings))).toMatchObject({ iso: "KZ" });
  });

  it("в поле номер страны вне разрешённых (старый логин): страна показывается и в списке остаётся", () => {
    const ru = login({ defaultCountry: "RU", countries: ["RU"] });
    const state = initialField("375291234567", ru);
    expect(state).toMatchObject({ kind: "phone", iso: "BY", digits: "291234567" });
    expect(selectableCountries(state, ru).map((c) => c.iso)).toEqual(["RU", "BY"]);
  });

  it("у поля только номера список — только разрешённые", () => {
    const only: FieldContext = {
      settings: { defaultCountry: "RU", countries: ["RU"] },
      textAllowed: false,
    };
    const state = initialField("", only);
    expect(selectableCountries(state, only).map((c) => c.iso)).toEqual(["RU"]);
    expect(paste("+375 29 123-45-67", only, state)).toBe(state);
  });
});

describe("начальное значение", () => {
  it("логин цифрами → номер", () => {
    const state = initialField("79990000001", login());
    expect(fieldText(state)).toBe("(999) 000-00-01");
    expect(fieldLogin(state)).toBe("79990000001");
  });

  it("с «+», с 8 и 10 цифр — тоже номер России", () => {
    expect(fieldLogin(initialField("+7 (999) 000-00-01", login()))).toBe("79990000001");
    expect(fieldLogin(initialField("89990000001", login()))).toBe("79990000001");
    expect(fieldLogin(initialField("9990000001", login()))).toBe("79990000001");
  });

  it("почта и пусто", () => {
    expect(initialField("a@b.ru", login())).toMatchObject({ kind: "text", text: "a@b.ru" });
    expect(initialField("", login())).toMatchObject({ kind: "phone", digits: "" });
    expect(initialField("123kapefa", login())).toMatchObject({ kind: "text" });
  });

  it("короткие цифры без «+» — не номер (обычный логин)", () => {
    expect(initialField("1234567", login())).toMatchObject({ kind: "text", text: "1234567" });
  });
});

describe("formatLogin — как показать готовый номер", () => {
  it("российский", () => {
    expect(formatLogin("79990000001")).toBe("+7 (999) 000-00-01");
    expect(formatLogin("+79990000001")).toBe("+7 (999) 000-00-01");
    expect(formatLogin("89990000001")).toBe("+7 (999) 000-00-01");
    expect(formatLogin("9990000001")).toBe("+7 (999) 000-00-01");
    expect(formatLogin("+7 (999) 000-00-0199")).toBe("+7 (999) 000-00-01");
  });

  it("другие страны — по таблице", () => {
    expect(formatLogin("+375291234567")).toBe("+375 (29) 123-45-67");
    expect(formatLogin("380501234567")).toBe("+380 (50) 123-45-67");
  });

  it("страна вне таблицы — «+» и цифры; почта и пусто — как есть", () => {
    expect(formatLogin("442079460958")).toBe("+442079460958");
    expect(formatLogin("+")).toBe("");
    expect(formatLogin("user@mail.ru")).toBe("user@mail.ru");
    expect(formatLogin("")).toBe("");
  });

  it("недобранный номер — по мере набора", () => {
    expect(formatLogin("7")).toBe("+7");
    expect(formatLogin("799")).toBe("+7 (99");
  });
});
