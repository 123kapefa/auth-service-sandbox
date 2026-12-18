import type { ExtendKcContext } from "keycloakify/login";
import type { KcEnvName, ThemeName } from "../kc.gen";

export type KcContextExtension = {
  themeName: ThemeName;
  properties: Record<KcEnvName, string> & {};
};

/**
 * Свои страницы плагина (code-login): ключ — имя шаблона из createForm(...), поля — атрибуты, которые ставит
 * аутентификатор (form.setAttribute). Keycloakify по ключу собирает .ftl в тему.
 */
type CodeScreen = {
  /** SMS или EMAIL — куда ушёл код. */
  codeChannel: "SMS" | "EMAIL";
  /** Как ушёл код: CALL — звонок-сброс (код — последние 4 цифры номера), SMS, EMAIL. */
  codeDelivery: "CALL" | "SMS" | "EMAIL";
  /** "true" — на экране звонка есть «Прислать SMS» (у проекта SMS включены). */
  codeSmsAvailable: string;
  /** Куда отправлен код — как показать пользователю. */
  codeTarget: string;
  /** Через сколько секунд можно запросить новый код ("0" — уже можно). */
  codeResendAfter: string;
  /** Сколько цифр в коде (политика плагина). */
  codeLength: string;
  /** "true" — следующий код уйдёт только с капчей (поле smart-token в форме). */
  captchaRequired?: string;
  /** "true" — код не ушёл без капчи: экран «Проверка» (капча и та же отправка ещё раз). */
  captchaStep?: string;
  /** Ключ клиента Яндекс SmartCaptcha (нет — капча не настроена; sandbox-stub — галочка заглушки стенда). */
  captchaSiteKey?: string;
  /** "true" — подтверждение привязки внешнего входа (Яндекс ID, Госуслуги) кодом, а не вход (17.4). */
  codeLink?: string;
  /** "true" — первый экран привязки: «мы отправим код на ****» с кнопкой «Отправить код»; код ещё не отправлен. */
  codeLinkStart?: string;
  /** Alias внешнего сервиса из контекста входа (yandex, esia); пусто — сервис неизвестен. Имя берёт тема. */
  codeLinkProvider?: string;
};

export type KcContextExtensionPerPage = {
  /** Смена номера (действие platform-update-phone): шаг phone — новый номер, code — код на него (как у входа). */
  "platform-update-phone.ftl": Partial<CodeScreen> & {
    phoneStep: "phone" | "code";
    /** Нынешний номер с «+» (нет — номера не было). */
    phoneCurrent?: string;
    /** Меняли меньше суток назад: когда снова можно (ISO). */
    phoneNextAllowed?: string;
  };
  /** Вход в два шага (PasswordLoginForm). Без loginStep — прежняя форма в один шаг (подтверждение пароля при привязке). */
  "login.ftl": {
    /** login — телефон или почта; password — пароль сразу; methods — список способов (пароль выключен). */
    loginStep?: "login" | "password" | "methods";
    /** Способы шага 2 через запятую по цене: passkey, email-code, phone-code. */
    loginMethods?: string;
    /** Что ввели на шаге 1 — как показать (номер с «+»). */
    loginDisplay?: string;
    /** Почта и номер из аккаунта, скрытые частично (шаг «способы»). */
    loginEmailHint?: string;
    loginPhoneHint?: string;
    /** Единственный способ — открыть сам (passkey). */
    loginAutoStart?: string;
    /** Чем входят в проекте (10.7): «phone,email», «phone» или «email» — подпись поля логина. */
    loginKinds?: string;
    /** Ссылка на вход сотрудников: человек шёл через него, но вход перезапустился на публичную страницу (20.6). */
    staffLoginUrl?: string;
  };
  "platform-code-login.ftl": CodeScreen;
  /** Согласие на обработку персональных данных (действие platform-consent, 15.1). */
  "platform-consent.ftl": {
    /** https-ссылка на документ; открывается в новой вкладке. */
    consentUrl: string;
    /** Краткий текст проекта над кнопками (может быть пустым). */
    consentText?: string;
    /** Версия документа, с которой соглашаются. */
    consentVersion: string;
  };
  /** Второй фактор для ролей с правами управления (действие platform-admin-second-factor, 17.1): выбор способа. */
  "platform-admin-second-factor.ftl": {
    /**
     * Что показать: setup — выбор способа (фактора у человека нет); key-only — «войдите ключом» (ключ есть, вошли без него);
     * sign-in-again — «войдите заново» (открытая сессия без отметки второго фактора). В последних двух настройки нет.
     */
    adminFactorMode: "setup" | "key-only" | "sign-in-again";
    /** "true" — ключи доступа включены в проекте (иначе — только приложение-аутентификатор). */
    adminFactorPasskeyAvailable: string;
    /** "true" — у человека уже есть ключ доступа, но в этом входе он не предъявлен. */
    adminFactorHasPasskey: string;
  };
  /** Регистрация ключа доступа; platformPasskeyOffer "true" — это предложение после входа по коду (10.6). */
  "webauthn-register.ftl": PasskeyOffer;
  "webauthn-error.ftl": PasskeyOffer;
};

type PasskeyOffer = {
  /** "true" — экран «Входите без кода» (действие platform-passkey-offer) с «Не сейчас». */
  platformPasskeyOffer?: string;
  /** Способ входа в переходном периоде проекта (10.7): «phone:2026-11-05» — предложение при каждом входе. */
  platformSignInTransition?: string;
  /** "true" — страница показана внутри требования второго фактора (platform-admin-second-factor): без «Не сейчас» и «Отмены». */
  platformAdminSecondFactor?: string;
};

export type KcContext = ExtendKcContext<KcContextExtension, KcContextExtensionPerPage>;
