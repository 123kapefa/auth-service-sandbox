package platform.keycloak.auth;

import org.jboss.logging.Logger;
import org.keycloak.authentication.AuthenticationFlowContext;
import org.keycloak.authentication.authenticators.broker.AbstractIdpAuthenticator;
import org.keycloak.authentication.authenticators.broker.util.SerializedBrokeredIdentityContext;
import org.keycloak.models.UserModel;

/**
 * Уведомление «к вашему аккаунту привязан внешний вход» (17.4): письмо на подтверждённую почту, а без неё — SMS в рамках
 * дневного бюджета (AccountNoticeResource, событие linked). Уходит, когда человек подтвердил привязку (паролем или кодом),
 * — владелец аккаунта узнаёт о новом способе входа, даже если привязку сделал не он. Сбой отправки вход не ломает.
 */
final class LinkNotice {

    private static final Logger LOG = Logger.getLogger(LinkNotice.class);

    private LinkNotice() {
    }

    static void send(AuthenticationFlowContext context, UserModel user) {
        try {
            SerializedBrokeredIdentityContext broker = SerializedBrokeredIdentityContext.readFromAuthenticationSession(
                context.getAuthenticationSession(), AbstractIdpAuthenticator.BROKERED_CONTEXT_NOTE);
            if (broker == null || broker.getIdentityProviderId() == null) {
                return;
            }
            new AccountNoticeResource(context.getSession()).sendLinked(context.getRealm(), user, broker.getIdentityProviderId());
        } catch (RuntimeException e) {
            LOG.warnf("Уведомление о привязке внешнего входа для %s не отправлено: %s", user.getId(), PersonalData.errorType(e));
        }
    }
}
