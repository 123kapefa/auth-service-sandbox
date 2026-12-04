import { describe, expect, it } from "vitest";
import { formatLogin, initialLoginField, nextLogin, toLogin, typeLogin } from "../phone";

describe("formatLogin — как видно в поле", () => {
  it("российский номер — +7 и маска по мере набора", () => {
    expect(formatLogin("7")).toBe("+7");
    expect(formatLogin("799")).toBe("+7 (99");
    expect(formatLogin("7999")).toBe("+7 (999)");
    expect(formatLogin("79990000001")).toBe("+7 (999) 000-00-01");
  });

  it("с 8 и 10 цифр без кода — тоже +7", () => {
    expect(formatLogin("89990000001")).toBe("+7 (999) 000-00-01");
    expect(formatLogin("9990000001")).toBe("+7 (999) 000-00-01");
  });

  it("уже оформленный номер не меняется; лишние цифры не набираются", () => {
    expect(formatLogin("+7 (999) 000-00-01")).toBe("+7 (999) 000-00-01");
    expect(formatLogin("+7 (999) 000-00-0199")).toBe("+7 (999) 000-00-01");
  });

  it("другие страны — «+» и цифры; «+8…» набран явно — не трогаем", () => {
    expect(formatLogin("+375291234567")).toBe("+375291234567");
    expect(formatLogin("+8")).toBe("+8");
  });

  it("почта и пустое — как есть, одинокий «+» убирается", () => {
    expect(formatLogin("user@mail.ru")).toBe("user@mail.ru");
    expect(formatLogin("")).toBe("");
    expect(formatLogin("+")).toBe("");
  });
});

describe("toLogin — что уходит на сервер", () => {
  it("номер в любом виде — цифры с кодом страны", () => {
    expect(toLogin("+7 (999) 000-00-01")).toBe("79990000001");
    expect(toLogin("8 999 000 00 01")).toBe("79990000001");
    expect(toLogin("9990000001")).toBe("79990000001");
    expect(toLogin("+375291234567")).toBe("375291234567");
  });

  it("почта и прочее — как есть", () => {
    expect(toLogin("user@mail.ru")).toBe("user@mail.ru");
    expect(toLogin("ivan")).toBe("ivan");
  });
});

describe("nextLogin — правка поля", () => {
  it("Backspace по знаку маски стирает и цифру", () => {
    expect(nextLogin("+7 (999)", "+7 (999")).toBe("+7 (99");
    expect(nextLogin("+7 (999) 000-0", "+7 (999) 000-")).toBe("+7 (999) 000");
  });

  it("обычный набор и стирание цифры — как обычно", () => {
    expect(nextLogin("+7 (99", "+7 (999")).toBe("+7 (999)");
    expect(nextLogin("+7 (999) 0", "+7 (999) ")).toBe("+7 (999)");
    expect(nextLogin("+7", "")).toBe("");
  });

  it("почта — без маски", () => {
    expect(nextLogin("user@mail.r", "user@mail.ru")).toBe("user@mail.ru");
  });
});

describe("formatLogin в поле «телефон или почта» (ambiguous)", () => {
  it("с 7, 8, 9 или «+» — маска, как и раньше", () => {
    expect(formatLogin("9", true)).toBe("+7 (9");
    expect(formatLogin("89990000001", true)).toBe("+7 (999) 000-00-01");
    expect(formatLogin("+375291234567", true)).toBe("+375291234567");
    expect(formatLogin("+", true)).toBe("+");
  });

  it("с другой цифры — не трогаем: это может быть почта, а иностранный номер набирают с «+»", () => {
    expect(formatLogin("1", true)).toBe("1");
    expect(formatLogin("123", true)).toBe("123");
    expect(formatLogin("123kapefa@gmail.com", true)).toBe("123kapefa@gmail.com");
  });
});

describe("typeLogin — набор в поле «телефон или почта»", () => {
  const type = (keys: string) => {
    let state = initialLoginField("");
    for (const key of keys) {
      state = typeLogin(state, state.value + key);
    }
    return state;
  };

  it("почта с цифры 1–6 — без «+»", () => {
    expect(type("123kapefa@gmail.com").value).toBe("123kapefa@gmail.com");
  });

  it("почта, которая начинается с 9 или 8: после буквы возвращается то, что набрали, а не «+7 (9»", () => {
    expect(type("9abc@mail.ru").value).toBe("9abc@mail.ru");
    expect(type("89kapefa@mail.ru").value).toBe("89kapefa@mail.ru");
  });

  it("номер набирается с маской", () => {
    expect(type("9990000001").value).toBe("+7 (999) 000-00-01");
    expect(type("89990000001").value).toBe("+7 (999) 000-00-01");
  });

  it("иностранный номер: «+» и цифры", () => {
    expect(type("+375291234567").value).toBe("+375291234567");
  });
});
