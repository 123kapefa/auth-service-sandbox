import { getKcClsx } from "keycloakify/login/lib/kcClsx";
import type { PageProps } from "keycloakify/login/pages/PageProps";
import type { I18n } from "../i18n";
import type { KcContext } from "../KcContext";
import { useSubmitting } from "../lib/use-submitting";

type Props = PageProps<Extract<KcContext, { pageId: "platform-consent.ftl" }>, I18n>;

/**
 * Согласие на обработку персональных данных (плагин code-login, действие platform-consent, 15.1): краткий текст
 * проекта, ссылка на документ (новая вкладка) и две кнопки. «Не согласен» — вход не продолжается: Keycloak возвращает
 * человека в приложение с ошибкой access_denied.
 */
export default function Consent(props: Props) {
  const { kcContext, i18n, doUseDefaultCss, Template, classes } = props;
  const { kcClsx } = getKcClsx({ doUseDefaultCss, classes });
  const { url, consentUrl, consentText } = kcContext;
  const { msg, msgStr } = i18n;
  const { submitting, markSubmitting } = useSubmitting();
  // Сервер отдаёт только https-ссылку; тема всё равно не рисует ничего другого (javascript:, data:).
  const link = consentUrl.startsWith("https://") ? consentUrl : undefined;

  return (
    <Template
      kcContext={kcContext}
      i18n={i18n}
      doUseDefaultCss={doUseDefaultCss}
      classes={classes}
      displayMessage={false}
      headerNode={msg("platformConsentTitle")}
    >
      <p id="platform-consent-intro" className="mb-4 text-sm leading-relaxed">
        {msg("platformConsentIntro")}
      </p>
      {consentText && (
        <p id="platform-consent-text" className="mb-4 whitespace-pre-line text-sm leading-relaxed">
          {consentText}
        </p>
      )}
      {link && (
        <p className="mb-6 text-sm">
          <a
            id="platform-consent-link"
            href={link}
            target="_blank"
            rel="noopener noreferrer"
            className="underline underline-offset-4"
          >
            {msg("platformConsentDocument")}
          </a>
        </p>
      )}
      <form action={url.loginAction} method="post" onSubmit={markSubmitting} className="grid gap-2">
        <button
          id="platform-consent-accept"
          name="accept"
          value="true"
          type="submit"
          disabled={submitting}
          className={kcClsx("kcButtonClass", "kcButtonPrimaryClass", "kcButtonBlockClass")}
        >
          {msgStr("platformConsentAgree")}
        </button>
        <button
          id="platform-consent-decline"
          name="decline"
          value="true"
          type="submit"
          disabled={submitting}
          className={kcClsx("kcButtonClass", "kcButtonSecondaryClass", "kcButtonBlockClass")}
        >
          {msgStr("platformConsentDecline")}
        </button>
      </form>
      <p className="mt-4 text-center text-sm text-muted-foreground">
        {msg("platformConsentDeclineHint")}
      </p>
    </Template>
  );
}
