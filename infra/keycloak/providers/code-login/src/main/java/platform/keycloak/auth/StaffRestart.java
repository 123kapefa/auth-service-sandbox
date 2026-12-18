package platform.keycloak.auth;

import java.net.URI;
import java.util.Optional;

import org.keycloak.authentication.AuthenticationFlowContext;
import org.keycloak.authentication.AuthenticationProcessor;
import org.keycloak.models.IdentityProviderModel;
import org.keycloak.protocol.oidc.endpoints.AuthorizationEndpoint;
import org.keycloak.services.Urls;
import org.keycloak.services.managers.ClientSessionCode;
import org.keycloak.sessions.AuthenticationSessionModel;

/**
 * Возврат во вход сотрудников после перезапуска входа (20.6). Вход, начатый через «Сотрудников» (сервис входа добавляет параметр platform_staff=1), после
 * «страница входа открыта слишком долго» (expired_code) Keycloak перезапускает без kc_idp_hint: человек оказывается на публичной странице проекта, где
 * кнопки входа сотрудников нет (hideOnLogin), и вход паролем или кодом для админа не даёт нужных прав. Параметр Keycloak хранит в сессии входа и в
 * cookie перезапуска (client_request_param_*), поэтому страница узнаёт, что человек шёл во вход сотрудников, и даёт ссылку на него.
 */
final class StaffRestart {

    static final String PARAM = "platform_staff";
    static final String ALIAS = "staff";

    private StaffRestart() {
    }

    /** Параметр в сессии входа: человек шёл через вход сотрудников. */
    static boolean requested(String note) {
        return "1".equals(note);
    }

    /** Ссылка на вход сотрудников для страницы входа проекта; пусто — человек шёл не оттуда или провайдера в проекте нет. */
    static Optional<String> link(AuthenticationFlowContext context) {
        AuthenticationSessionModel authSession = context.getAuthenticationSession();
        if (authSession == null || !requested(authSession.getClientNote(AuthorizationEndpoint.LOGIN_SESSION_NOTE_ADDITIONAL_REQ_PARAMS_PREFIX + PARAM))) {
            return Optional.empty();
        }

        IdentityProviderModel provider = context.getSession().identityProviders().getByAlias(ALIAS);
        if (provider == null || !provider.isEnabled()) {
            return Optional.empty();
        }

        String code = new ClientSessionCode(context.getSession(), context.getRealm(), authSession).getOrGenerateCode();
        String clientData = AuthenticationProcessor.getClientData(context.getSession(), authSession);
        URI location = Urls.identityProviderAuthnRequest(
            context.getUriInfo().getBaseUri(), ALIAS, context.getRealm().getName(), code, authSession.getClient().getClientId(), authSession.getTabId(),
            clientData, null);
        return Optional.of(location.toString());
    }
}
