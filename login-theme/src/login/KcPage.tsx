import type { ClassKey } from "keycloakify/login";
import DefaultPage from "keycloakify/login/DefaultPage";
import { lazy, Suspense } from "react";
import { classes } from "./classes";
import { useI18n } from "./i18n";
import type { KcContext } from "./KcContext";
import "./styles.css";
import Template from "./Template";

const UserProfileFormFields = lazy(() => import("keycloakify/login/UserProfileFormFields"));
const CodeLogin = lazy(() => import("./pages/CodeLogin"));
const AdminSecondFactor = lazy(() => import("./pages/AdminSecondFactor"));
const Consent = lazy(() => import("./pages/Consent"));
const Login = lazy(() => import("./pages/Login"));
const LoginResetPassword = lazy(() => import("./pages/LoginResetPassword"));
const PasskeyRegister = lazy(() => import("./pages/PasskeyRegister"));
const UpdatePhone = lazy(() => import("./pages/UpdatePhone"));
const LoginOtp = lazy(() => import("./pages/LoginOtp"));

/** Страница по pageId Keycloak: свои — свёрстаны в pages/, остальные — стандартные Keycloakify в нашем каркасе. */
export default function KcPage({ kcContext }: { kcContext: KcContext }) {
  const { i18n } = useI18n({ kcContext });

  return (
    <Suspense>
      {(() => {
        switch (kcContext.pageId) {
          case "login.ftl":
            return (
              <Login
                kcContext={kcContext}
                i18n={i18n}
                classes={pageClasses}
                Template={Template}
                doUseDefaultCss={false}
              />
            );
          case "login-otp.ftl":
            return (
              <LoginOtp
                kcContext={kcContext}
                i18n={i18n}
                classes={pageClasses}
                Template={Template}
                doUseDefaultCss={false}
              />
            );
          case "login-reset-password.ftl":
            return (
              <LoginResetPassword
                kcContext={kcContext}
                i18n={i18n}
                classes={pageClasses}
                Template={Template}
                doUseDefaultCss={false}
              />
            );
          case "platform-code-login.ftl":
            return (
              <CodeLogin
                kcContext={kcContext}
                i18n={i18n}
                classes={pageClasses}
                Template={Template}
                doUseDefaultCss={false}
              />
            );
          case "platform-consent.ftl":
            return (
              <Consent
                kcContext={kcContext}
                i18n={i18n}
                classes={pageClasses}
                Template={Template}
                doUseDefaultCss={false}
              />
            );
          case "platform-admin-second-factor.ftl":
            return (
              <AdminSecondFactor
                kcContext={kcContext}
                i18n={i18n}
                classes={pageClasses}
                Template={Template}
                doUseDefaultCss={false}
              />
            );
          case "platform-update-phone.ftl":
            return (
              <UpdatePhone
                kcContext={kcContext}
                i18n={i18n}
                classes={pageClasses}
                Template={Template}
                doUseDefaultCss={false}
              />
            );
          case "webauthn-register.ftl":
          case "webauthn-error.ftl":
            // Ошибка ключа при входе (не добавление) — стандартная страница.
            if (
              kcContext.pageId === "webauthn-register.ftl" ||
              kcContext.platformPasskeyOffer === "true" ||
              kcContext.platformAdminSecondFactor === "true" ||
              kcContext.isAppInitiatedAction
            ) {
              return (
                <PasskeyRegister
                  kcContext={kcContext}
                  i18n={i18n}
                  classes={pageClasses}
                  Template={Template}
                  doUseDefaultCss={false}
                />
              );
            }
            return (
              <DefaultPage
                kcContext={kcContext}
                i18n={i18n}
                classes={pageClasses}
                Template={Template}
                doUseDefaultCss={false}
                UserProfileFormFields={UserProfileFormFields}
                doMakeUserConfirmPassword
              />
            );
          default:
            return (
              <DefaultPage
                kcContext={kcContext}
                i18n={i18n}
                classes={pageClasses}
                Template={Template}
                doUseDefaultCss={false}
                UserProfileFormFields={UserProfileFormFields}
                doMakeUserConfirmPassword
              />
            );
        }
      })()}
    </Suspense>
  );
}

const pageClasses: { [key in ClassKey]?: string } = classes;
