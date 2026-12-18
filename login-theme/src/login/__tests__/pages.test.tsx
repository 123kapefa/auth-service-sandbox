import { act, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import KcPage from "../KcPage";
import { getKcContextMock } from "../mocks";

describe("страница входа", () => {
  it("«Телефон или почта», пароль, «Войти по коду», «Показать» — и номер с маской, код страны отдельно", async () => {
    render(<KcPage kcContext={getKcContextMock({ pageId: "login.ftl", overrides: {} })} />);

    const login = await screen.findByLabelText("Телефон или почта");
    expect(screen.getByLabelText("Пароль")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Войти по коду" })).toHaveAttribute(
      "name",
      "codeLogin",
    );
    expect(screen.getByRole("button", { name: "Показать" })).toBeInTheDocument();

    await userEvent.type(login, "9990000001");
    expect(login).toHaveValue("(999) 000-00-01");
    expect(screen.getByRole("combobox", { name: "Страна и код набора" })).toHaveValue("RU");
  });

  it("на сервер уходит логин: номер цифрами с 7, почта как есть", async () => {
    const { container } = render(
      <KcPage kcContext={getKcContextMock({ pageId: "login.ftl", overrides: {} })} />,
    );
    const login = await screen.findByLabelText("Телефон или почта");
    const sent = () => container.querySelector<HTMLInputElement>('input[name="username"]')?.value;

    await userEvent.type(login, "9990000001");
    expect(sent()).toBe("79990000001");

    await userEvent.clear(login);
    await userEvent.type(login, "user@mail.ru");
    expect(sent()).toBe("user@mail.ru");
  });

  it("неверный логин или пароль — ошибка у полей, без общей плашки", async () => {
    render(
      <KcPage
        kcContext={getKcContextMock({
          pageId: "login.ftl",
          overrides: {
            login: { username: "79990000001" },
            message: { type: "error", summary: "Неправильное имя пользователя или пароль." },
            messagesPerField: {
              existsError: (...fields: string[]) =>
                fields.includes("username") || fields.includes("password"),
              get: () => "Неправильное имя пользователя или пароль.",
              getFirstError: () => "Неправильное имя пользователя или пароль.",
              exists: () => true,
              printIfExists: <T,>(_field: string, text: T) => text,
            },
          },
        })}
      />,
    );

    const login = await screen.findByLabelText("Телефон или почта");
    expect(login).toHaveValue("(999) 000-00-01");
    expect(login).toHaveAttribute("aria-invalid", "true");
    expect(screen.getByLabelText("Пароль")).toHaveAttribute("aria-invalid", "true");
    expect(screen.getAllByRole("alert")).toHaveLength(1);
    expect(screen.getByRole("alert")).toHaveTextContent(
      "Неправильное имя пользователя или пароль.",
    );
  });
});

describe("вход в два шага", () => {
  const page = (overrides: Record<string, unknown>) => (
    <KcPage kcContext={getKcContextMock({ pageId: "login.ftl", overrides })} />
  );

  it("шаг 1: только телефон или почта и «Продолжить»; внешний вход тут же", async () => {
    render(page({ loginStep: "login" }));

    expect(await screen.findByLabelText("Телефон или почта")).toBeInTheDocument();
    expect(screen.queryByLabelText("Пароль")).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Войти по коду" })).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Продолжить" })).toHaveAttribute("name", "next");
    expect(screen.getByRole("link", { name: "Яндекс ID" })).toBeInTheDocument();
  });

  it("шаг 2 с паролем: что ввели, «Изменить», пароль сразу и код на то, что ввели", async () => {
    render(
      page({ loginStep: "password", loginMethods: "phone-code", loginDisplay: "+79990000001" }),
    );

    expect(await screen.findByLabelText("Пароль")).toBeInTheDocument();
    expect(screen.getByText("Введите пароль")).toBeInTheDocument();
    expect(screen.getByText("+7 (999) 000-00-01")).toBeInTheDocument();
    const change = screen.getByRole("button", { name: "Изменить" });
    expect(change).toHaveAttribute("name", "changeLogin");
    // Enter в поле пароля жмёт первую кнопку формы пароля: «Войти», а «Изменить» — в своей форме.
    const passwordForm = (screen.getByLabelText("Пароль") as HTMLInputElement).form;
    expect((change as HTMLButtonElement).form).not.toBe(passwordForm);
    // Кнопка по умолчанию — первая кнопка отправки, принадлежащая форме (form.elements, как у браузера).
    const submits = Array.from(passwordForm?.elements ?? []).filter(
      (element) => element instanceof HTMLButtonElement && element.type === "submit",
    );
    expect(submits[0]).toHaveAttribute("name", "login");
    expect(screen.queryByLabelText("Телефон или почта")).not.toBeInTheDocument();
    // Ввели номер — «Звонок»: код уходит из формы пароля, но пароль не нужен.
    const code = screen.getByRole("button", { name: "Звонок" });
    expect(code).toHaveAttribute("name", "codeLogin");
    expect(code).toHaveAttribute("value", "phone-code");
    expect((code as HTMLButtonElement).form).toBe(passwordForm);
    expect(screen.getByRole("link", { name: "Забыли пароль?" })).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Яндекс ID" })).not.toBeInTheDocument();
  });

  it("шаг 2 с паролем, ввели почту — «Код на почту»", async () => {
    render(
      page({ loginStep: "password", loginMethods: "email-code", loginDisplay: "a@sandbox.test" }),
    );

    const code = await screen.findByRole("button", { name: "Код на почту" });
    expect(code).toHaveAttribute("value", "email-code");
    expect(screen.queryByRole("button", { name: "Звонок" })).not.toBeInTheDocument();
  });

  it("вход сотрудников перезапустился на публичную страницу — ссылка обратно (20.6)", async () => {
    render(page({ loginStep: "login", staffLoginUrl: "https://kc.example/realms/shop/broker/staff/login?x=1" }));
    const link = await screen.findByRole("link", { name: "Войти как сотрудник" });
    expect(link).toHaveAttribute("href", "https://kc.example/realms/shop/broker/staff/login?x=1");
  });

  it("обычный вход — ссылки на вход сотрудников нет", async () => {
    render(page({ loginStep: "login" }));
    await screen.findByLabelText(/Телефон|Почта|Номер/);
    expect(screen.queryByRole("link", { name: "Войти как сотрудник" })).not.toBeInTheDocument();
  });

  it("в проекте только телефон или только почта — подпись поля", async () => {
    const { unmount } = render(page({ loginStep: "login", loginKinds: "phone" }));
    expect(await screen.findByLabelText("Номер телефона")).toBeInTheDocument();
    unmount();

    render(page({ loginStep: "login", loginKinds: "email" }));
    expect(await screen.findByLabelText("Почта")).toBeInTheDocument();
  });

  it("шаг 2 без пароля: способы по цене, почта и номер скрыты частично", async () => {
    render(
      page({
        loginStep: "methods",
        loginMethods: "email-code,phone-code",
        loginDisplay: "+79990000001",
        loginEmailHint: "s***@sandbox.test",
        loginPhoneHint: "+7 *** ***-**-01",
      }),
    );

    expect(await screen.findByText("Как войти?")).toBeInTheDocument();
    expect(screen.queryByLabelText("Пароль")).not.toBeInTheDocument();
    const buttons = screen.getAllByRole("button", { name: /^(Код на почту|Звонок)/ });
    expect(buttons.map((button) => button.textContent)).toEqual([
      "@Код на почтуна s***@sandbox.test",
      "☎Звонокна +7 *** ***-**-01 — код в номере звонящего",
    ]);
    expect(buttons.map((button) => button.getAttribute("value"))).toEqual([
      "email-code",
      "phone-code",
    ]);
  });

  it("шаг 2 без пароля и без других способов — войти через Яндекс ID или Госуслуги", async () => {
    render(page({ loginStep: "methods", loginMethods: "", loginDisplay: "a@sandbox.test" }));

    expect(await screen.findByText(/Войдите через Яндекс ID или Госуслуги/)).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Госуслуги" })).toBeInTheDocument();
  });
});

describe("внешний вход", () => {
  it("после «или»: ключ доступа, Госуслуги и Яндекс ID — ссылки на вход через провайдера", async () => {
    render(
      <KcPage
        kcContext={getKcContextMock({
          pageId: "login.ftl",
          overrides: { loginStep: "login", enableWebAuthnConditionalUI: true } as Record<
            string,
            unknown
          >,
        })}
      />,
    );

    expect(await screen.findByText("или")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Войти с ключом доступа" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Госуслуги" })).toHaveAttribute("href", "#esia");
    expect(screen.getByRole("link", { name: "Яндекс ID" })).toHaveAttribute("href", "#yandex");
  });

  it("подтверждение пароля при привязке (логин известен) — только пароль: без кода и внешнего входа", async () => {
    render(
      <KcPage
        kcContext={getKcContextMock({ pageId: "login.ftl", overrides: { usernameHidden: true } })}
      />,
    );

    expect(await screen.findByLabelText("Пароль")).toBeInTheDocument();
    expect(screen.queryByLabelText("Телефон или почта")).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Войти по коду" })).not.toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Госуслуги" })).not.toBeInTheDocument();
  });
});

describe("вход по коду", () => {
  afterEach(() => vi.useRealTimers());

  it("куда отправлен код; «ещё раз» — после паузы, отсчёт идёт", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    render(
      <KcPage
        kcContext={getKcContextMock({
          pageId: "platform-code-login.ftl",
          overrides: { codeResendAfter: "2" },
        })}
      />,
    );

    await waitFor(() =>
      expect(
        screen.getByText("Отправили SMS с 6 цифрами на +7 999 ••• •• 01."),
      ).toBeInTheDocument(),
    );
    expect(screen.getByRole("heading", { name: "Код из SMS" })).toBeInTheDocument();
    expect(screen.getByLabelText("Код из SMS")).toHaveAttribute("autocomplete", "one-time-code");
    expect(screen.getByRole("link", { name: "Изменить" })).toBeInTheDocument();
    expect(screen.getByText("Отправить ещё раз — через 0:02")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Отправить ещё раз" })).toBeNull();

    await act(() => vi.advanceTimersByTimeAsync(1000));
    expect(screen.getByText("Отправить ещё раз — через 0:01")).toBeInTheDocument();

    await act(() => vi.advanceTimersByTimeAsync(1000));
    expect(screen.queryByText(/через 0:0/)).toBeNull();
    expect(screen.getByRole("button", { name: "Отправить ещё раз" })).toHaveAttribute(
      "name",
      "resend",
    );
  });

  it("звонок: «Вам звонят», 4 цифры; после паузы — «Звонок не пришёл?», «Прислать SMS» и «Позвонить ещё раз»", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    render(
      <KcPage
        kcContext={getKcContextMock({
          pageId: "platform-code-login.ftl",
          overrides: {
            codeDelivery: "CALL",
            codeSmsAvailable: "true",
            codeLength: "4",
            codeResendAfter: "1",
          },
        })}
      />,
    );

    expect(await screen.findByText("Вам звонят")).toBeInTheDocument();
    expect(screen.getByText(/последние 4 цифры/)).toBeInTheDocument();
    expect(screen.getByLabelText("Последние 4 цифры номера")).toBeInTheDocument();
    expect(screen.getByText("Позвонить ещё раз или прислать SMS — через 0:01")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Прислать SMS" })).toBeNull();

    await act(() => vi.advanceTimersByTimeAsync(1000));
    expect(screen.getByText("Звонок не пришёл?")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Прислать SMS" })).toHaveAttribute("name", "sendSms");
    expect(screen.getByRole("button", { name: "Позвонить ещё раз" })).toHaveAttribute(
      "name",
      "resend",
    );
  });

  it("SMS у проекта выключены — на экране звонка нет «Прислать SMS»", async () => {
    render(
      <KcPage
        kcContext={getKcContextMock({
          pageId: "platform-code-login.ftl",
          overrides: {
            codeDelivery: "CALL",
            codeSmsAvailable: "false",
            codeLength: "4",
            codeResendAfter: "0",
          },
        })}
      />,
    );
    await screen.findByRole("button", { name: "Позвонить ещё раз" });
    expect(screen.getByText(/не блокирует незнакомые номера\.$/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Прислать SMS" })).toBeNull();
  });

  it("в поле — только цифры и не больше длины кода; набрали все — форма уходит сама", async () => {
    const submit = vi
      .spyOn(HTMLFormElement.prototype, "requestSubmit")
      .mockImplementation(() => undefined);
    render(
      <KcPage kcContext={getKcContextMock({ pageId: "platform-code-login.ftl", overrides: {} })} />,
    );
    const code = await screen.findByLabelText("Код из SMS");

    await userEvent.type(code, "12a3");
    expect(code).toHaveValue("123");
    expect(screen.getByRole("button", { name: "Войти" })).toBeDisabled();
    expect(submit).not.toHaveBeenCalled();

    await userEvent.type(code, "45678");
    expect(code).toHaveValue("123456");
    await waitFor(() => expect(submit).toHaveBeenCalledOnce());
    submit.mockRestore();
  });

  // Без maxLength у поля: браузер обрезал бы вставку до фильтра, и «352 948» стало бы «35294».
  it("вставили код с пробелом и текстом — берутся цифры, форма уходит сама", async () => {
    const submit = vi
      .spyOn(HTMLFormElement.prototype, "requestSubmit")
      .mockImplementation(() => undefined);
    render(
      <KcPage kcContext={getKcContextMock({ pageId: "platform-code-login.ftl", overrides: {} })} />,
    );
    const code = await screen.findByLabelText("Код из SMS");

    await userEvent.click(code);
    await userEvent.paste("Код: 352 948");
    expect(code).toHaveValue("352948");
    await waitFor(() => expect(submit).toHaveBeenCalledOnce());
    submit.mockRestore();
  });

  it("письмом — свои подписи; паузы нет — кнопка «ещё раз» доступна", async () => {
    render(
      <KcPage
        kcContext={getKcContextMock({
          pageId: "platform-code-login.ftl",
          overrides: {
            codeChannel: "EMAIL",
            codeDelivery: "EMAIL",
            codeTarget: "c***@sandbox.test",
            codeResendAfter: "0",
          },
        })}
      />,
    );

    await waitFor(() =>
      expect(screen.getByText(/Письмо может прийти в «Спам»/)).toBeInTheDocument(),
    );
    expect(screen.getByRole("heading", { name: "Код из письма" })).toBeInTheDocument();
    expect(screen.getByLabelText("Код из письма")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Отправить ещё раз" })).toBeEnabled();
  });
});

describe("капча перед кодом", () => {
  it("«Проверка»: галочка заглушки стенда даёт smart-token, без неё «Позвонить» недоступна", async () => {
    const { container } = render(
      <KcPage
        kcContext={getKcContextMock({
          pageId: "platform-code-login.ftl",
          overrides: {
            codeDelivery: "CALL",
            codeLength: "4",
            captchaRequired: "true",
            captchaStep: "true",
            captchaSiteKey: "sandbox-stub",
            message: { type: "error", summary: "Подтвердите, что вы не робот" },
          },
        })}
      />,
    );

    expect(await screen.findByRole("heading", { name: "Проверка" })).toBeInTheDocument();
    expect(screen.queryByRole("alert")).toBeNull();
    const call = screen.getByRole("button", { name: "Позвонить" });
    expect(call).toBeDisabled();
    expect(call).toHaveAttribute("name", "resend");

    await userEvent.click(screen.getByLabelText(/Я не робот/));
    expect(call).toBeEnabled();
    expect(container.querySelector<HTMLInputElement>('input[name="smart-token"]')?.value).toBe(
      "sandbox-captcha-ok",
    );
    expect((call as HTMLButtonElement).form).toBe(
      container.querySelector('input[name="smart-token"]')?.closest("form"),
    );
  });
});

describe("подтверждение привязки внешнего входа кодом", () => {
  it("заголовок, пояснение, адрес скрыт частично без «Изменить», «Привязать» и «Отменить привязку»", async () => {
    render(
      <KcPage
        kcContext={getKcContextMock({
          pageId: "platform-code-login.ftl",
          overrides: {
            codeLink: "true",
            codeLinkProvider: "yandex",
            codeChannel: "EMAIL",
            codeDelivery: "EMAIL",
            codeTarget: "a***@sandbox.test",
          },
        })}
      />,
    );

    expect(
      await screen.findByRole("heading", { name: "Подтвердите привязку" }),
    ).toBeInTheDocument();
    expect(screen.getByText(/Такой аккаунт уже есть/)).toBeInTheDocument();
    // К чему привязывают — из контекста входа (alias), а не из профиля.
    expect(screen.getByText(/Вы привязываете к нему вход через Яндекс ID/)).toBeInTheDocument();
    expect(
      screen.getByText("a•••@sandbox.test", { selector: "#platform-login-display" }),
    ).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Изменить" })).toBeNull();
    expect(screen.getByRole("button", { name: "Привязать" })).toBeDisabled();
    expect(screen.getByRole("link", { name: "Отменить привязку" })).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Выбрать другой способ" })).toBeNull();
  });

  it("первый экран привязки: «мы отправим код на ****», кнопка «Отправить код» и «Отменить привязку»; поля кода нет", async () => {
    const { container } = render(
      <KcPage
        kcContext={getKcContextMock({
          pageId: "platform-code-login.ftl",
          overrides: {
            codeLink: "true",
            codeLinkStart: "true",
            codeLinkProvider: "esia",
            codeChannel: "EMAIL",
            codeDelivery: "EMAIL",
            codeTarget: "a***@sandbox.test",
          },
        })}
      />,
    );

    expect(
      await screen.findByRole("heading", { name: "Подтвердите привязку" }),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        /Вы привязываете к нему вход через Госуслуги.*отправим код на a•••@sandbox\.test/,
      ),
    ).toBeInTheDocument();
    const send = screen.getByRole("button", { name: "Отправить код" });
    expect(send).toBeEnabled();
    expect(send).toHaveAttribute("name", "linkSend");
    expect(container.querySelector('input[name="code"]')).toBeNull();
    expect(screen.getByRole("link", { name: "Отменить привязку" })).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Изменить" })).toBeNull();
  });

  it("неизвестный сервис в контексте — общее слово, а не подставленный текст", async () => {
    render(
      <KcPage
        kcContext={getKcContextMock({
          pageId: "platform-code-login.ftl",
          overrides: {
            codeLink: "true",
            codeLinkStart: "true",
            codeLinkProvider: "<b>evil</b>",
            codeChannel: "SMS",
            codeDelivery: "SMS",
            codeTarget: "+7 999 *** ** 01",
          },
        })}
      />,
    );

    expect(await screen.findByText(/через внешний сервис/)).toBeInTheDocument();
    expect(screen.queryByText(/evil/)).toBeNull();
  });

  it("обычный вход по коду — без привязки: «Изменить» и «Выбрать другой способ» на месте", async () => {
    render(
      <KcPage kcContext={getKcContextMock({ pageId: "platform-code-login.ftl", overrides: {} })} />,
    );

    expect(await screen.findByRole("link", { name: "Изменить" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Выбрать другой способ" })).toBeInTheDocument();
    expect(screen.queryByText(/Такой аккаунт уже есть/)).toBeNull();
  });
});

describe("«Забыли пароль?»", () => {
  it("номер — той же маской, на сервер уходит цифрами с 7", async () => {
    const { container } = render(
      <KcPage
        kcContext={getKcContextMock({ pageId: "login-reset-password.ftl", overrides: {} })}
      />,
    );
    const login = await screen.findByLabelText("Телефон или почта");

    await userEvent.type(login, "999 000-00-05");
    expect(login).toHaveValue("(999) 000-00-05");
    expect(container.querySelector<HTMLInputElement>('input[name="username"]')?.value).toBe(
      "79990000005",
    );
  });
});

describe("отправка формы", () => {
  // Заблокированная кнопка в отправку не попадает: блокировка — только после того, как браузер собрал данные.
  it("«Войти по коду» попадает в отправку, кнопки блокируются после", async () => {
    render(<KcPage kcContext={getKcContextMock({ pageId: "login.ftl", overrides: {} })} />);
    const code = await screen.findByRole("button", { name: "Войти по коду" });

    act(() => code.click());
    expect(code).toBeEnabled();
    await waitFor(() => expect(code).toBeDisabled());
  });

  it("«Отправить код ещё раз» попадает в отправку", async () => {
    render(
      <KcPage
        kcContext={getKcContextMock({
          pageId: "platform-code-login.ftl",
          overrides: { codeResendAfter: "0" },
        })}
      />,
    );
    const resend = await screen.findByRole("button", { name: "Отправить ещё раз" });

    act(() => resend.click());
    expect(resend).toBeEnabled();
    await waitFor(() => expect(resend).toBeDisabled());
  });
});

describe("стандартные страницы в нашем каркасе", () => {
  it("2FA: «Код из приложения», ячейки кода и «Подтвердить»", async () => {
    render(<KcPage kcContext={getKcContextMock({ pageId: "login-otp.ftl", overrides: {} })} />);
    expect(await screen.findByRole("heading", { name: "Код из приложения" })).toBeInTheDocument();
    expect(screen.getByLabelText("Одноразовый код")).toHaveAttribute("name", "otp");
    expect(screen.getByRole("button", { name: "Подтвердить" })).toBeDisabled();
  });

  it("выбор способа входа — по-русски, без английских названий", async () => {
    render(
      <KcPage
        kcContext={getKcContextMock({ pageId: "select-authenticator.ftl", overrides: {} })}
      />,
    );
    expect(await screen.findByText("Приложение-аутентификатор")).toBeInTheDocument();
    expect(screen.queryByText(/Authenticator Application/)).not.toBeInTheDocument();
  });

  it("коды восстановления — в списке с id, который тема оформляет без нумерации", async () => {
    const { container } = render(
      <KcPage
        kcContext={getKcContextMock({
          pageId: "login-recovery-authn-code-config.ftl",
          overrides: {},
        })}
      />,
    );
    await screen.findByText(/code-123/);
    expect(container.querySelector("#kc-recovery-codes-list")).not.toBeNull();
  });
});

describe("смена номера", () => {
  const page = (overrides: Record<string, unknown>) => (
    <KcPage kcContext={getKcContextMock({ pageId: "platform-update-phone.ftl", overrides })} />
  );

  it("новый номер: нынешний номер, поле, «Получить код» и «Отмена»", async () => {
    render(page({ phoneStep: "phone", phoneCurrent: "+79990000001" }));

    expect(await screen.findByText("Новый номер")).toBeInTheDocument();
    expect(screen.getByText("+7 (999) 000-00-01")).toBeInTheDocument();
    const phone = screen.getByLabelText("Новый номер телефона");
    expect(phone).toHaveAttribute("inputmode", "numeric");
    expect(screen.getByRole("button", { name: "Получить код" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Отмена" })).toHaveAttribute("name", "cancel-aia");

    await userEvent.type(phone, "9990000002");
    expect(phone).toHaveValue("(999) 000-00-02");
    // На сервер — цифры с кодом страны; режима почты нет: буква в поле не попадает.
    await userEvent.type(phone, "x");
    expect(phone).toHaveValue("(999) 000-00-02");
    expect(document.querySelector<HTMLInputElement>('input[name="phone"]')?.value).toBe(
      "79990000002",
    );
  });

  it("меняли меньше суток назад — без поля, с причиной", async () => {
    render(
      page({
        phoneStep: "phone",
        phoneNextAllowed: "2026-10-07T12:00:00Z",
        message: {
          type: "error",
          summary: "Номер можно менять раз в сутки. Снова — примерно через 5 ч.",
        },
      }),
    );

    expect(await screen.findByRole("alert")).toHaveTextContent("раз в сутки");
    expect(screen.queryByLabelText("Новый номер телефона")).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Получить код" })).not.toBeInTheDocument();
  });

  it("код: экран звонка, «Сменить номер», «Изменить» — другой номер, «Отмена»", async () => {
    render(
      page({
        phoneStep: "code",
        codeChannel: "SMS",
        codeDelivery: "CALL",
        codeSmsAvailable: "true",
        codeTarget: "+79990000002",
        codeResendAfter: "30",
        codeLength: "4",
      }),
    );

    expect(await screen.findByText("+7 (999) 000-00-02")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Сменить номер" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Изменить" })).toHaveAttribute("name", "changePhone");
    expect(screen.getByRole("button", { name: "Отмена" })).toHaveAttribute("name", "cancel-aia");
    expect(screen.queryByText("Выбрать другой способ")).not.toBeInTheDocument();
  });
});

describe("предложение ключа доступа", () => {
  it("после входа по коду: «Входите без кода», «Добавить ключ доступа», «Не сейчас»", async () => {
    render(
      <KcPage
        kcContext={getKcContextMock({
          pageId: "webauthn-register.ftl",
          overrides: { platformPasskeyOffer: "true" },
        })}
      />,
    );

    expect(await screen.findByText("Входите без кода")).toBeInTheDocument();
    expect(screen.getByText(/Face ID, отпечатку или PIN/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Добавить ключ доступа" })).toHaveAttribute(
      "type",
      "button",
    );
    expect(screen.getByRole("button", { name: "Не сейчас" })).toHaveAttribute("name", "skip");
    expect(screen.getByText(/Спросим снова через 30 дней/)).toBeInTheDocument();
    expect(screen.queryByLabelText(/Выполнить выход/)).not.toBeInTheDocument();
    expect(document.getElementById("register")).toContainElement(
      document.getElementById("clientDataJSON"),
    );
  });

  it("переходный период: какой способ выключат и когда, спросим при следующем входе", async () => {
    render(
      <KcPage
        kcContext={getKcContextMock({
          pageId: "webauthn-register.ftl",
          overrides: {
            platformPasskeyOffer: "true",
            platformSignInTransition: "phone:2026-11-05",
          } as { platformPasskeyOffer?: string; platformSignInTransition?: string },
        })}
      />,
    );

    expect(await screen.findByText("Добавьте другой способ входа")).toBeInTheDocument();
    expect(
      screen.getByText(/Вход по телефону в проекте выключится после 05\.11\.2026/),
    ).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Не сейчас" })).toHaveAttribute("name", "skip");
    expect(screen.getByText(/Спросим при следующем входе/)).toBeInTheDocument();
    expect(screen.queryByText(/через 30 дней/)).not.toBeInTheDocument();
  });

  it("не получилось: «Попробовать ещё раз» и «Не сейчас»", async () => {
    render(
      <KcPage
        kcContext={getKcContextMock({
          pageId: "webauthn-error.ftl",
          overrides: { platformPasskeyOffer: "true" },
        })}
      />,
    );

    expect(await screen.findByRole("alert")).toHaveTextContent("Не получилось добавить ключ");
    const retry = screen.getByRole("button", { name: "Попробовать ещё раз" });
    expect(retry.closest("form")?.elements.namedItem("isSetRetry")).toHaveValue("retry");
    expect(screen.getByRole("button", { name: "Не сейчас" })).toHaveAttribute("name", "skip");
  });

  it("из кабинета: «Ключ доступа», «Добавить ключ доступа» и «Отмена», без «Не сейчас»", async () => {
    render(
      <KcPage
        kcContext={getKcContextMock({
          pageId: "webauthn-register.ftl",
          overrides: { isAppInitiatedAction: true },
        })}
      />,
    );

    expect(await screen.findByText(/без пароля и кода/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Добавить ключ доступа" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Отмена" })).toHaveAttribute("name", "cancel-aia");
    expect(screen.queryByRole("button", { name: "Не сейчас" })).not.toBeInTheDocument();
    expect(screen.queryByText(/Спросим снова/)).not.toBeInTheDocument();
    const logout = screen.getByLabelText("Выполнить выход на других устройствах");
    expect(logout).toHaveAttribute("name", "logout-sessions");
    expect(logout).not.toBeChecked();
    expect(logout.closest("form")?.id).toBe("register");
  });

  it("ошибка ключа при входе — стандартная страница", async () => {
    render(
      <KcPage
        kcContext={getKcContextMock({
          pageId: "webauthn-error.ftl",
          overrides: { isAppInitiatedAction: false },
        })}
      />,
    );

    await waitFor(() => expect(document.getElementById("kc-try-again")).toBeInTheDocument());
    expect(screen.queryByText(/Не получилось добавить ключ/)).not.toBeInTheDocument();
  });
});

describe("согласие на обработку данных", () => {
  const page = (overrides: Record<string, unknown> = {}) => (
    <KcPage kcContext={getKcContextMock({ pageId: "platform-consent.ftl", overrides })} />
  );

  it("текст проекта, ссылка в новой вкладке, «Согласен» и «Не согласен»", async () => {
    render(page({ consentText: "Мы обрабатываем данные для входа." }));

    expect(await screen.findByText("Согласие на обработку данных")).toBeInTheDocument();
    expect(screen.getByText("Мы обрабатываем данные для входа.")).toBeInTheDocument();
    const link = screen.getByRole("link", { name: "Документ об обработке персональных данных" });
    expect(link).toHaveAttribute("href", "https://example.com/privacy");
    expect(link).toHaveAttribute("target", "_blank");
    expect(link.getAttribute("rel")).toContain("noopener");
    expect(screen.getByRole("button", { name: "Согласен" })).toHaveAttribute("name", "accept");
    expect(screen.getByRole("button", { name: "Не согласен" })).toHaveAttribute("name", "decline");
  });

  it("без текста проекта — только вводная строка; ссылка не https — не рисуется", async () => {
    render(page({ consentUrl: "javascript:alert(1)" }));

    expect(await screen.findByText("Согласие на обработку данных")).toBeInTheDocument();
    expect(screen.queryByText("Мы обрабатываем данные для входа.")).not.toBeInTheDocument();
    expect(document.getElementById("platform-consent-link")).toBeNull();
  });
});

describe("второй фактор для ролей с правами управления", () => {
  const page = (overrides: Record<string, unknown> = {}) => (
    <KcPage
      kcContext={getKcContextMock({ pageId: "platform-admin-second-factor.ftl", overrides })}
    />
  );

  it("выбор: приложение-аутентификатор или ключ доступа, «Не сейчас» нет", async () => {
    render(page());

    expect(await screen.findByText("Нужен второй фактор")).toBeInTheDocument();
    expect(screen.getByText(/Для вашей роли нужен второй фактор/)).toBeInTheDocument();
    const totp = screen.getByRole("button", { name: "Приложение-аутентификатор" });
    expect(totp).toHaveAttribute("name", "choice");
    expect(totp).toHaveAttribute("value", "totp");
    expect(screen.getByRole("button", { name: "Ключ доступа" })).toHaveAttribute(
      "value",
      "passkey",
    );
    expect(screen.queryByRole("button", { name: "Не сейчас" })).not.toBeInTheDocument();
    expect(document.getElementById("platform-admin-factor-has-passkey")).toBeNull();
  });

  it("ключи выключены в проекте — только приложение; ключ уже есть — подсказка", async () => {
    render(page({ adminFactorPasskeyAvailable: "false", adminFactorHasPasskey: "true" }));

    expect(
      await screen.findByRole("button", { name: "Приложение-аутентификатор" }),
    ).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Ключ доступа" })).not.toBeInTheDocument();
    expect(document.getElementById("platform-admin-factor-has-passkey")).toBeInTheDocument();
  });

  it("выбор: есть ссылка «Выйти» — перезапуск входа", async () => {
    render(page());

    // href — url.loginRestartFlowUrl из kcContext (в макете «#»)
    const exit = await screen.findByRole("link", { name: "Выйти" });
    expect(exit).toHaveAttribute("href");
  });

  it("есть только ключ, вошли без него: «войдите ключом», кнопок настройки нет, есть «Выйти / войти иначе»", async () => {
    render(page({ adminFactorMode: "key-only", adminFactorHasPasskey: "true" }));

    expect(await screen.findByText("Войдите ключом доступа")).toBeInTheDocument();
    expect(
      screen.queryByRole("button", { name: "Приложение-аутентификатор" }),
    ).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Ключ доступа" })).not.toBeInTheDocument();
    expect(document.querySelector("form[method='post']")).toBeNull();
    expect(screen.getByRole("link", { name: "Выйти / войти иначе" })).toHaveAttribute("href");
  });

  it("открытая сессия без второго фактора: «войдите заново», без настройки", async () => {
    render(page({ adminFactorMode: "sign-in-again" }));

    expect(await screen.findByText("Войдите заново")).toBeInTheDocument();
    expect(
      screen.queryByRole("button", { name: "Приложение-аутентификатор" }),
    ).not.toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Войти заново" })).toBeInTheDocument();
  });

  it("добавление ключа в этом требовании — без «Не сейчас» и «Отмены», с «Выбрать другой способ»", async () => {
    render(
      <KcPage
        kcContext={getKcContextMock({
          pageId: "webauthn-register.ftl",
          overrides: { platformAdminSecondFactor: "true", isAppInitiatedAction: false },
        })}
      />,
    );

    expect(
      await screen.findByRole("button", { name: "Добавить ключ доступа" }),
    ).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Не сейчас" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Отмена" })).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Выбрать другой способ" })).toHaveAttribute(
      "name",
      "back",
    );
  });
});
