import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { loadBranding } from "../branding";
import { LoginInput } from "../components/LoginInput";
import { DEFAULT_PHONE_SETTINGS } from "../lib/countries";

/** Настройки поля номера приходят вместе с оформлением проекта — так же, как на странице входа. */
async function projectPhone(phone: unknown) {
  vi.stubGlobal(
    "fetch",
    vi.fn().mockResolvedValue(new Response(JSON.stringify({ name: "Проект", phone }))),
  );
  await loadBranding("shop");
}

function field(props: { defaultValue?: string; invalid?: boolean } = {}) {
  const result = render(
    <>
      <label htmlFor="username">Телефон или почта</label>
      <LoginInput
        className="input"
        defaultValue={props.defaultValue ?? ""}
        autoComplete="username"
        invalid={props.invalid ?? false}
        describedBy="input-error"
        countryLabel="Страна и код набора"
        lengthMessage={(range, dial) => `После +${dial} должно быть цифр: ${range}`}
      />
    </>,
  );
  const input = screen.getByLabelText("Телефон или почта");
  const sent = () =>
    result.container.querySelector<HTMLInputElement>('input[name="username"]')?.value;
  return { input, sent };
}

afterEach(async () => {
  vi.unstubAllGlobals();
  await projectPhone(DEFAULT_PHONE_SETTINGS);
  vi.unstubAllGlobals();
});

describe("поле «телефон или почта»: код страны отдельно", () => {
  it("номер: слева выбор страны (+7 по умолчанию), справа — национальная часть с маской", async () => {
    await projectPhone(DEFAULT_PHONE_SETTINGS);
    const { input, sent } = field();
    const country = screen.getByRole("combobox", { name: "Страна и код набора" });

    expect(country).toHaveValue("RU");
    // Смешанное поле «телефон или почта»: клавиатура с буквами, иначе на телефоне не перейти в почту.
    expect(input).toHaveAttribute("inputmode", "text");
    await userEvent.type(input, "9990000001");
    expect(input).toHaveValue("(999) 000-00-01");
    expect(sent()).toBe("79990000001");
  });

  it("выбрали Беларусь — своя маска и свой код на сервер", async () => {
    await projectPhone(DEFAULT_PHONE_SETTINGS);
    const { input, sent } = field();

    await userEvent.selectOptions(screen.getByRole("combobox"), "BY");
    await userEvent.type(input, "291234567");

    expect(input).toHaveValue("(29) 123-45-67");
    expect(sent()).toBe("375291234567");
  });

  it("вставка «+375 29…» сама выбирает страну", async () => {
    await projectPhone(DEFAULT_PHONE_SETTINGS);
    const { input, sent } = field();

    await userEvent.click(input);
    await userEvent.paste("+375 29 123-45-67");

    expect(screen.getByRole("combobox")).toHaveValue("BY");
    expect(input).toHaveValue("(29) 123-45-67");
    expect(sent()).toBe("375291234567");
  });

  it("вставка «+7 999…» — номер с кодом страны", async () => {
    await projectPhone(DEFAULT_PHONE_SETTINGS);
    const { input, sent } = field();

    await userEvent.click(input);
    await userEvent.paste("+7 999 000 00 01");

    expect(input).toHaveValue("(999) 000-00-01");
    expect(sent()).toBe("79990000001");
  });

  it("8 или 7 в начале ничего не отбрасывают; номер длиннее нужного не уходит на сервер, а показывает ошибку", async () => {
    await projectPhone(DEFAULT_PHONE_SETTINGS);
    const submit = vi.fn((event: { preventDefault: () => void }) => event.preventDefault());
    render(
      <form onSubmit={submit}>
        <label htmlFor="username">Телефон или почта</label>
        <LoginInput
          className="input"
          defaultValue=""
          autoComplete="username"
          invalid={false}
          describedBy="input-error"
          countryLabel="Страна и код набора"
          lengthMessage={(range, dial) => `После +${dial} должно быть цифр: ${range}`}
        />
        <button type="submit">Продолжить</button>
      </form>,
    );
    const input = screen.getByLabelText("Телефон или почта");

    await userEvent.type(input, "89990000001");
    // Набранное не пропадает: видно всё, включая первую 8.
    expect(input).toHaveValue("(899) 900-00-001");
    // Пока набирают — не ругаемся.
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "Продолжить" }));
    expect(submit).not.toHaveBeenCalled();
    expect(screen.getByRole("alert")).toHaveTextContent("После +7 должно быть цифр: 10");

    // Убрали лишнюю цифру — форма уходит.
    await userEvent.type(input, "{Backspace}{Backspace}");
    await userEvent.clear(input);
    await userEvent.type(input, "9990000001");
    await userEvent.click(screen.getByRole("button", { name: "Продолжить" }));
    expect(submit).toHaveBeenCalledTimes(1);
  });

  it("почта с цифры: выбор страны исчезает, всё набранное остаётся, фокус не теряется", async () => {
    await projectPhone(DEFAULT_PHONE_SETTINGS);
    const { input, sent } = field();

    await userEvent.type(input, "123kapefa@gmail.com");

    expect(input).toHaveValue("123kapefa@gmail.com");
    expect(sent()).toBe("123kapefa@gmail.com");
    expect(screen.queryByRole("combobox")).not.toBeInTheDocument();
    expect(input).toHaveAttribute("inputmode", "email");
    expect(input).toHaveFocus();
  });

  it("почта «9abc@mail.ru»: без «+» и кода", async () => {
    await projectPhone(DEFAULT_PHONE_SETTINGS);
    const { input, sent } = field();

    await userEvent.type(input, "9abc@mail.ru");

    expect(input).toHaveValue("9abc@mail.ru");
    expect(sent()).toBe("9abc@mail.ru");
  });

  it("стёрли всё — снова режим номера, список стран вернулся", async () => {
    await projectPhone(DEFAULT_PHONE_SETTINGS);
    const { input, sent } = field();

    await userEvent.type(input, "ivan@mail.ru");
    expect(screen.queryByRole("combobox")).not.toBeInTheDocument();
    await userEvent.clear(input);

    expect(screen.getByRole("combobox")).toBeInTheDocument();
    // Смешанное поле «телефон или почта»: клавиатура с буквами, иначе на телефоне не перейти в почту.
    expect(input).toHaveAttribute("inputmode", "text");
    await userEvent.type(input, "9990000001");
    expect(sent()).toBe("79990000001");
    expect(input).toHaveFocus();
  });

  it("одна страна в настройках проекта — вместо списка неизменяемая плашка с кодом", async () => {
    await projectPhone({ defaultCountry: "BY", countries: ["BY"] });
    const { input, sent } = field();

    expect(screen.queryByRole("combobox")).not.toBeInTheDocument();
    expect(screen.getByText("+375")).toBeInTheDocument();
    await userEvent.type(input, "291234567");
    expect(sent()).toBe("375291234567");
  });

  it("страна по умолчанию и список — из настроек проекта", async () => {
    await projectPhone({ defaultCountry: "KZ", countries: ["RU", "KZ", "BY"] });
    field();

    const country = screen.getByRole("combobox");
    expect(country).toHaveValue("KZ");
    expect(screen.getAllByRole("option").map((option) => option.textContent)).toEqual([
      "Россия +7",
      "Беларусь +375",
      "Казахстан +7",
    ]);
  });

  it("логин-номер при открытии: цифры в поле, страна выбрана по коду", async () => {
    await projectPhone(DEFAULT_PHONE_SETTINGS);
    const { input, sent } = field({ defaultValue: "375291234567" });

    expect(screen.getByRole("combobox")).toHaveValue("BY");
    expect(input).toHaveValue("(29) 123-45-67");
    expect(sent()).toBe("375291234567");
  });

  it("ошибка и описание — как у обычного поля: подпись, aria-invalid, aria-describedby", async () => {
    await projectPhone(DEFAULT_PHONE_SETTINGS);
    const { input } = field({ invalid: true });

    expect(input).toHaveAttribute("aria-invalid", "true");
    expect(input).toHaveAttribute("aria-describedby", "input-error");
    expect(input).toHaveAttribute("autocomplete", "username");
    expect(input).toHaveAttribute("id", "username");
  });

  it("нет ответа плагина — вся таблица стран и Россия: как раньше", async () => {
    vi.stubGlobal("fetch", vi.fn().mockResolvedValue(new Response("", { status: 404 })));
    await loadBranding("shop"); // оформления нет: страница работает с настройками по умолчанию
    field();

    expect(screen.getByRole("combobox")).toHaveValue("RU");
    expect(screen.getAllByRole("option")).toHaveLength(14);
  });
});
