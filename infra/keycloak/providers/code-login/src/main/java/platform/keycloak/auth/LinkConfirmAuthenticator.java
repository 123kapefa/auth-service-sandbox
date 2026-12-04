package platform.keycloak.auth;

import org.keycloak.authentication.AuthenticationFlowContext;
import org.keycloak.authentication.AuthenticationFlowError;
import org.keycloak.authentication.Authenticator;
import org.keycloak.authentication.authenticators.broker.AbstractIdpAuthenticator;
import org.keycloak.events.Errors;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.RealmModel;
import org.keycloak.models.UserModel;
import org.keycloak.models.credential.PasswordCredentialModel;

/**
 * Шаг «подтвердите, что учётная запись ваша» при привязке Госуслуг или Яндекс ID к существующему аккаунту (17.4).
 * Аккаунт известен заранее — тот, с чьим телефоном или почтой совпал человек. Чем подтверждать — LinkConfirmRules:
 * пароль, если им можно войти (LinkPasswordForm — как раньше), иначе код на подтверждённую почту или номер этого
 * аккаунта (LinkCodeStep). Выбор запоминается в сессии входа: пока человек подтверждает, способ не меняется.
 */
final class LinkConfirmAuthenticator implements Authenticator {

    static final String NOTE_MODE = "platform.link.mode";

    private final LinkPasswordForm password;
    private final LinkCodeStep code;

    LinkConfirmAuthenticator(LinkPasswordForm password, LinkCodeStep code) {
        this.password = password;
        this.code = code;
    }

    @Override
    public void authenticate(AuthenticationFlowContext context) {
        UserModel user = existing(context);
        LinkConfirmRules.Mode mode = mode(context.getSession(), context.getRealm(), user);
        context.getAuthenticationSession().setAuthNote(NOTE_MODE, mode.name());
        run(context, user, mode, true);
    }

    @Override
    public void action(AuthenticationFlowContext context) {
        UserModel user = existing(context);
        String noted = context.getAuthenticationSession().getAuthNote(NOTE_MODE);
        // Незнакомая заметка — не ошибка: способ определяется заново по правилам.
        LinkConfirmRules.Mode mode = LinkConfirmRules.noted(noted).orElseGet(() -> mode(context.getSession(), context.getRealm(), user));
        run(context, user, mode, false);
    }

    private void run(AuthenticationFlowContext context, UserModel user, LinkConfirmRules.Mode mode, boolean first) {
        if (mode == LinkConfirmRules.Mode.PASSWORD) {
            if (first) {
                password.authenticate(context);
            } else {
                password.action(context);
            }
            return;
        }
        context.setUser(user);
        if (code == null) {
            // Плагин входа по коду не подключён — отправлять нечем.
            context.getEvent().user(user).error(Errors.NOT_ALLOWED);
            context.failure(AuthenticationFlowError.INTERNAL_ERROR);
        } else if (first) {
            code.authenticate(context, user);
        } else {
            code.action(context, user);
        }
    }

    private static UserModel existing(AuthenticationFlowContext context) {
        return AbstractIdpAuthenticator.getExistingUser(context.getSession(), context.getRealm(), context.getAuthenticationSession());
    }

    private static LinkConfirmRules.Mode mode(KeycloakSession session, RealmModel realm, UserModel user) {
        boolean hasPassword = user.credentialManager().getStoredCredentialsByTypeStream(PasswordCredentialModel.TYPE).findAny().isPresent();
        return LinkConfirmRules.mode(hasPassword, SignInMethods.isDisabled(session, realm, user, SignInMethods.PASSWORD));
    }

    @Override
    public boolean requiresUser() {
        return false;
    }

    @Override
    public boolean configuredFor(KeycloakSession session, RealmModel realm, UserModel user) {
        return true;
    }

    @Override
    public void setRequiredActions(KeycloakSession session, RealmModel realm, UserModel user) {
        // обязательных действий нет
    }

    @Override
    public void close() {
        password.close();
    }
}
