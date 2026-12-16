package platform.keycloak.auth;

import java.nio.charset.StandardCharsets;
import java.util.Map;

import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.FormParam;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.core.HttpHeaders;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.Response;
import jakarta.ws.rs.core.UriInfo;

import org.jboss.logging.Logger;
import org.keycloak.broker.oidc.OIDCIdentityProviderConfig;
import org.keycloak.common.ClientConnection;
import org.keycloak.common.util.Time;
import org.keycloak.crypto.KeyWrapper;
import org.keycloak.crypto.SignatureProvider;
import org.keycloak.executors.ExecutorsProvider;
import org.keycloak.jose.jws.JWSInput;
import org.keycloak.keys.loader.PublicKeyStorageManager;
import org.keycloak.models.FederatedIdentityModel;
import org.keycloak.models.IdentityProviderModel;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.RealmModel;
import org.keycloak.models.UserModel;
import org.keycloak.models.UserSessionModel;
import org.keycloak.models.utils.KeycloakModelUtils;
import org.keycloak.services.managers.AuthenticationManager;
import org.keycloak.services.resource.RealmResourceProvider;
import org.keycloak.util.JsonSerialization;

/**
 * POST /realms/{realm}/platform-staff-logout — приём back-channel logout от входа сотрудников (19.2, ADR 0039). Блокировка рабочего аккаунта в realm staff завершает его сессии
 * в staff, и staff шлёт стандартный logout_token сюда (адрес — backchannel.logout.url клиента проекта в staff). Плагин проверяет подпись ключами провайдера staff (JWKS), издателя,
 * адресата и свежесть (StaffLogoutRules), находит человека по привязке провайдера (sub) и отвечает сразу, а через пару секунд сверяет сессии проекта с состоянием staff (20.2):
 * не осталось живых сессий рабочего аккаунта — закрывает все сессии проекта и отзывает токены; остались (выход на одном устройстве) — закрывает только сессии, чьей сессии в staff уже нет.
 * Keycloak сам шлёт back-channel logout клиентам проекта, и сервис входа отзывает токены (ADR 0004). Права не даёт и ничего другого не делает. Обычный OIDC-провайдер Keycloak 26 такой токен не принимает (проверено в 19.1).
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
            String staffRealmName = staffRealmName(config);
            String staffUserId = (String) claims.get("sub");
            var uri = session.getContext().getUri();
            var connection = session.getContext().getConnection();
            var headers = session.getContext().getRequestHeaders();
            var factory = session.getKeycloakSessionFactory();
            String realmId = realm.getId();
            String userId = user.getId();
            int requestTime = Time.currentTime();
            Runnable reconcile = () -> {
                // Первая проверка — когда Keycloak закончил закрывать сессии, вторая — страховка на случай долгой транзакции; обе безопасно повторять.
                boolean succeeded = false;
                for (long delay : new long[] {1500, 6000}) {
                    try {
                        Thread.sleep(delay);
                        KeycloakModelUtils.runJobInTransaction(factory, inner -> reconcile(inner, realmId, userId, staffRealmName, staffUserId, requestTime, uri, connection, headers));
                        succeeded = true;
                    } catch (InterruptedException e) {
                        Thread.currentThread().interrupt();
                        return;
                    } catch (RuntimeException e) {
                        LOG.warn("Сверка сессий проекта после выхода из входа сотрудников не удалась", e);
                    }
                }
                if (!succeeded) {
                    // Ни одна сверка не отработала — не оставляем живых сессий: закрываем всё, как до 20.2.
                    try {
                        KeycloakModelUtils.runJobInTransaction(factory, inner -> {
                            RealmModel r = inner.realms().getRealm(realmId);
                            if (r == null) {
                                return;
                            }
                            inner.getContext().setRealm(r);
                            UserModel u = inner.users().getUserById(r, userId);
                            if (u != null) {
                                closeAll(inner, r, u, requestTime, uri, connection, headers);
                            }
                        });
                    } catch (RuntimeException e) {
                        LOG.error("Не удалось закрыть сессии проекта после выхода из входа сотрудников", e);
                    }
                }
            };
            try {
                session.getProvider(ExecutorsProvider.class).getExecutor("platform-staff-logout").submit(reconcile);
            } catch (RuntimeException e) {
                // Не вышло запустить сверку — закрываем всё сразу, как до 20.2: лучше лишнее, чем живая сессия заблокированного.
                LOG.warnf("Сверку не запустили (%s), закрываем все сессии проекта", e.getClass().getSimpleName());
                closeAll(session, realm, user, requestTime, uri, connection, headers);
            }
        }
        return Response.ok("{}", MediaType.APPLICATION_JSON).build();
    }

    /** Имя realm входа сотрудников — из издателя провайдера (…/realms/{имя}). */
    private static String staffRealmName(OIDCIdentityProviderConfig config) {
        String issuer = config.getIssuer();
        return issuer.substring(issuer.lastIndexOf("/realms/") + "/realms/".length());
    }

    /**
     * Сверка сессий проекта с состоянием staff (20.2), в своей транзакции после того, как Keycloak закончил закрытие. Не осталось живых сессий рабочего аккаунта в staff — закрываем
     * всё и отзываем токены (как «Выйти везде»); остались — только сессии проекта, чьей сессии в staff уже нет, остальные устройства не трогаем.
     */
    private static void reconcile(KeycloakSession inner, String realmId, String userId, String staffRealmName, String staffUserId, int requestTime,
                                  UriInfo uri, ClientConnection connection, HttpHeaders headers) {
        RealmModel realm = inner.realms().getRealm(realmId);
        if (realm == null) {
            return;
        }
        // В фоновой транзакции нет запроса, а кеш пользователей требует текущий realm («Session not bound to a realm»).
        inner.getContext().setRealm(realm);
        UserModel user = inner.users().getUserById(realm, userId);
        if (user == null) {
            return;
        }
        RealmModel staffRealm = inner.realms().getRealmByName(staffRealmName);
        UserModel staffUser = staffRealm == null ? null : inner.users().getUserById(staffRealm, staffUserId);
        long live = staffUser == null ? 0 : inner.sessions().getUserSessionsStream(staffRealm, staffUser)
            .filter(userSession -> userSession.getState() != UserSessionModel.State.LOGGING_OUT).count();
        StaffLogoutRules.Scope scope = StaffLogoutRules.scope(staffUser != null && staffUser.isEnabled(), live);
        if (scope == StaffLogoutRules.Scope.ALL) {
            int closed = closeAll(inner, realm, user, requestTime, uri, connection, headers);
            LOG.infof("Вход сотрудников завершил сессии рабочего аккаунта в проекте %s: живых сессий в staff нет, закрыто %d", realm.getName(), closed);
            return;
        }
        var toClose = inner.sessions().getUserSessionsStream(realm, user)
            .filter(userSession -> userSession.getState() != UserSessionModel.State.LOGGING_OUT)
            .filter(userSession -> StaffLogoutRules.closeWhenDeadLink(userSession.getBrokerSessionId(), staffSessionId -> {
                UserSessionModel staffSession = inner.sessions().getUserSession(staffRealm, staffSessionId);
                return staffSession != null && staffSession.getState() != UserSessionModel.State.LOGGING_OUT;
            }))
            .toList();
        toClose.forEach(userSession -> logoutQuietly(inner, realm, userSession, uri, connection, headers));
        LOG.infof("Вход сотрудников завершил сессии рабочего аккаунта в проекте %s: живых сессий в staff %d, закрыто только с мёртвой связью: %d", realm.getName(), live, toClose.size());
    }

    /**
     * Как «Выйти везде» в админке Keycloak: токены, выданные до этого момента, перестают действовать, сессии завершаются, клиентам уходит back-channel logout. Сессии проекта в состоянии
     * «выходит» (человек вышел из проекта сам, и браузер ещё идёт через вход сотрудников обратно, 19.4) пропускаем: их завершит Keycloak на возврате (logout_response).
     */
    private static int closeAll(KeycloakSession inner, RealmModel realm, UserModel user, int requestTime, UriInfo uri, ClientConnection connection, HttpHeaders headers) {
        // notBefore — по времени получения logout-токена, а не «сейчас»: повторный проход сверки не должен сбросить токены нового входа и закрыть сессию, начатую уже после выхода.
        inner.users().setNotBeforeForUser(realm, user, requestTime);
        var toClose = inner.sessions().getUserSessionsStream(realm, user)
            .filter(userSession -> userSession.getState() != UserSessionModel.State.LOGGING_OUT)
            .filter(userSession -> userSession.getStarted() <= requestTime)
            .toList();
        toClose.forEach(userSession -> logoutQuietly(inner, realm, userSession, uri, connection, headers));
        return toClose.size();
    }

    /** Ошибка на одной сессии не должна обрывать закрытие остальных (и откатывать транзакцию). */
    private static void logoutQuietly(KeycloakSession inner, RealmModel realm, UserSessionModel userSession, UriInfo uri, ClientConnection connection, HttpHeaders headers) {
        try {
            AuthenticationManager.backchannelLogout(inner, realm, userSession, uri, connection, headers, false);
        } catch (RuntimeException e) {
            LOG.warnf(e, "Не удалось завершить сессию проекта %s после выхода из входа сотрудников", realm.getName());
        }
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
