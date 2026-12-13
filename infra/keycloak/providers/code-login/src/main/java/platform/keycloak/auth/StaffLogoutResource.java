package platform.keycloak.auth;

import java.nio.charset.StandardCharsets;
import java.util.Map;

import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.FormParam;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.Response;

import org.jboss.logging.Logger;
import org.keycloak.broker.oidc.OIDCIdentityProviderConfig;
import org.keycloak.common.util.Time;
import org.keycloak.crypto.KeyWrapper;
import org.keycloak.crypto.SignatureProvider;
import org.keycloak.jose.jws.JWSInput;
import org.keycloak.keys.loader.PublicKeyStorageManager;
import org.keycloak.models.FederatedIdentityModel;
import org.keycloak.models.IdentityProviderModel;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.RealmModel;
import org.keycloak.models.UserModel;
import org.keycloak.models.UserSessionModel;
import org.keycloak.services.managers.AuthenticationManager;
import org.keycloak.services.resource.RealmResourceProvider;
import org.keycloak.util.JsonSerialization;

/**
 * POST /realms/{realm}/platform-staff-logout — приём back-channel logout от входа сотрудников (19.2, ADR 0039). Блокировка рабочего аккаунта в realm staff завершает его сессии
 * в staff, и staff шлёт стандартный logout_token сюда (адрес — backchannel.logout.url клиента проекта в staff). Плагин проверяет подпись ключами провайдера staff (JWKS), издателя,
 * адресата и свежесть (StaffLogoutRules), находит человека по привязке провайдера (sub) и завершает все его сессии в проекте: Keycloak сам шлёт back-channel logout клиентам проекта,
 * и сервис входа отзывает токены (ADR 0004). Права не даёт и ничего другого не делает. Обычный OIDC-провайдер Keycloak 26 такой токен не принимает (проверено в 19.1).
 */
public final class StaffLogoutResource implements RealmResourceProvider {

    private static final Logger LOG = Logger.getLogger(StaffLogoutResource.class);

    private final KeycloakSession session;

    public StaffLogoutResource(KeycloakSession session) {
        this.session = session;
    }

    @Override
    public Object getResource() {
        return this;
    }

    @Override
    public void close() {
    }

    @POST
    @Consumes(MediaType.APPLICATION_FORM_URLENCODED)
    public Response logout(@FormParam("logout_token") String logoutToken) {
        RealmModel realm = session.getContext().getRealm();
        IdentityProviderModel model = session.identityProviders().getByAlias(StaffLogoutRules.ALIAS);
        if (model == null || !model.isEnabled()) {
            return Response.status(Response.Status.NOT_FOUND).build();
        }
        OIDCIdentityProviderConfig config = new OIDCIdentityProviderConfig(model);
        Map<String, Object> claims = verified(realm, config, logoutToken);
        if (claims == null) {
            return Response.status(Response.Status.BAD_REQUEST).type(MediaType.APPLICATION_JSON).entity("{\"error\":\"invalid_request\"}").build();
        }
        String reason = StaffLogoutRules.reject(claims, config.getIssuer(), config.getClientId(), Time.currentTime());
        if (reason != null) {
            LOG.warnf("Отказ в приёме logout_token входа сотрудников: %s", reason);
            return Response.status(Response.Status.BAD_REQUEST).type(MediaType.APPLICATION_JSON).entity("{\"error\":\"invalid_request\"}").build();
        }

        UserModel user = session.users().getUserByFederatedIdentity(realm, new FederatedIdentityModel(StaffLogoutRules.ALIAS, (String) claims.get("sub"), null));
        if (user != null) {
            // Как «Выйти везде» в админке Keycloak: токены, выданные до этого момента, перестают действовать, сессии завершаются, клиентам уходит back-channel logout.
            session.users().setNotBeforeForUser(realm, user, Time.currentTime());
            // Сессия проекта в состоянии «выходит» — человек вышел из проекта сам и браузер ещё идёт через вход сотрудников обратно (19.4): её завершит Keycloak на
            // возврате (logout_response). Завершить раньше — значит оставить браузер на ошибке «нет сессии» вместо возврата на сайт.
            session.sessions().getUserSessionsStream(realm, user).filter(userSession -> userSession.getState() != UserSessionModel.State.LOGGING_OUT).toList().forEach(userSession ->
                AuthenticationManager.backchannelLogout(session, realm, userSession, session.getContext().getUri(), session.getContext().getConnection(),
                    session.getContext().getRequestHeaders(), false));
            LOG.infof("Вход сотрудников завершил сессии рабочего аккаунта в проекте %s", realm.getName());
        }
        return Response.ok("{}", MediaType.APPLICATION_JSON).build();
    }

    /** Содержимое токена, если подпись верна ключами провайдера; иначе null. */
    private Map<String, Object> verified(RealmModel realm, OIDCIdentityProviderConfig config, String token) {
        if (token == null || token.isBlank()) {
            return null;
        }
        try {
            JWSInput jws = new JWSInput(token);
            KeyWrapper key = PublicKeyStorageManager.getIdentityProviderKeyWrapper(session, realm, config, jws);
            SignatureProvider signature = session.getProvider(SignatureProvider.class, jws.getHeader().getRawAlgorithm());
            if (key == null || signature == null
                || !signature.verifier(key).verify(jws.getEncodedSignatureInput().getBytes(StandardCharsets.UTF_8), jws.getSignature())) {
                LOG.warn("Отказ в приёме logout_token входа сотрудников: подпись не подошла");
                return null;
            }
            @SuppressWarnings("unchecked")
            Map<String, Object> claims = JsonSerialization.readValue(jws.getContent(), Map.class);
            return claims;
        } catch (Exception e) {
            LOG.warn("Отказ в приёме logout_token входа сотрудников: токен не разобран");
            return null;
        }
    }
}
