import { getKcClsx } from "keycloakify/login/lib/kcClsx";
import type { PageProps } from "keycloakify/login/pages/PageProps";
import type { I18n } from "../i18n";
import type { KcContext } from "../KcContext";
import { useSubmitting } from "../lib/use-submitting";

type Props = PageProps<Extract<KcContext, { pageId: "platform-admin-second-factor.ftl" }>, I18n>;

/**
 * Второй фактор для ролей с правами управления (плагин code-login, действие platform-admin-second-factor, 17.1):
 * «Для вашей роли нужен второй фактор» и выбор — приложение-аутентификатор или ключ доступа (если ключи включены в
 * проекте). «Не сейчас» нет: пока фактора нет, вход не завершается. Дальше работают стандартные страницы Keycloak
 * (настройка приложения; добавление ключа — PasskeyRegister с «Выбрать другой способ»).
 */
export default function AdminSecondFactor(props: Props) {
  const { kcContext, i18n, doUseDefaultCss, Template, classes } = props;
  const { kcClsx } = getKcClsx({ doUseDefaultCss, classes });
  const { url, adminFactorPasskeyAvailable, adminFactorHasPasskey } = kcContext;
  const { msg, msgStr } = i18n;
  const { submitting, markSubmitting } = useSubmitting();
  const passkey = adminFactorPasskeyAvailable === "true";

  return (
    <Template
      kcContext={kcContext}
      i18n={i18n}
      doUseDefaultCss={doUseDefaultCss}
      classes={classes}
      displayMessage={false}
      headerNode={msg("platformAdminFactorTitle")}
    >
      <p id="platform-admin-factor-intro" className="mb-4 text-sm leading-relaxed">
        {msg("platformAdminFactorIntro")}
      </p>
      {adminFactorHasPasskey === "true" && (
        <p id="platform-admin-factor-has-passkey" className="mb-4 text-sm leading-relaxed">
          {msg("platformAdminFactorHasPasskey")}
        </p>
      )}
      <form action={url.loginAction} method="post" onSubmit={markSubmitting} className="grid gap-2">
        <button
          id="platform-admin-factor-totp"
          name="choice"
          value="totp"
          type="submit"
          disabled={submitting}
          className={kcClsx("kcButtonClass", "kcButtonPrimaryClass", "kcButtonBlockClass")}
        >
          {msgStr("platformAdminFactorTotp")}
        </button>
        <p className="mb-2 text-sm text-muted-foreground">{msg("platformAdminFactorTotpHint")}</p>
        {passkey && (
          <>
            <button
              id="platform-admin-factor-passkey"
              name="choice"
              value="passkey"
              type="submit"
              disabled={submitting}
              className={kcClsx("kcButtonClass", "kcButtonPrimaryClass", "kcButtonBlockClass")}
            >
              {msgStr("platformAdminFactorPasskey")}
            </button>
            <p className="mb-2 text-sm text-muted-foreground">
              {msg("platformAdminFactorPasskeyHint")}
            </p>
          </>
        )}
      </form>
      <p className="mt-4 text-center text-sm text-muted-foreground">
        {msg("platformAdminFactorNoSkip")}
      </p>
    </Template>
  );
}
