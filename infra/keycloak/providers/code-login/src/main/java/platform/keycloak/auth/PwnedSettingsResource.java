package platform.keycloak.auth;

import java.util.LinkedHashMap;
import java.util.Map;

import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.NotAuthorizedException;
import jakarta.ws.rs.PUT;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.Response;

import org.keycloak.models.KeycloakSession;
import org.keycloak.models.PasswordPolicy;
import org.keycloak.models.RealmModel;
import org.keycloak.models.RoleModel;
import org.keycloak.policy.PasswordPolicyProvider;
import org.keycloak.provider.ProviderFactory;
import org.keycloak.services.managers.AppAuthManager;
import org.keycloak.services.managers.AuthenticationManager.AuthResult;
import org.keycloak.services.resource.RealmResourceProvider;

/**
 * /realms/{realm}/platform-pwned — проверка паролей по базам утечек (политика realm platformPwned).
 * GET settings → {"enabled": bool, "available": bool}; PUT settings {"enabled": bool} — включить или выключить политику в
 * политике паролей realm (остальные правила не трогаются). available — сервис проверки не выключен настройкой плагина
 * (api-url=off): если нет, политика ничего не проверяет, сколько ни включай. Только с токеном учётки с ролью manage-sign-in.
 */
public final class PwnedSettingsResource implements RealmResourceProvider {

    private final KeycloakSession session;

    public PwnedSettingsResource(KeycloakSession session) {
        this.session = session;
    }

    @Override
    public Object getResource() {
        return this;
    }

    @Override
    public void close() {
    }

    @GET
    @Path("settings")
    @Produces(MediaType.APPLICATION_JSON)
    public Response settings() {
        RealmModel realm = session.getContext().getRealm();
        Response denied = checkManager(realm);
        return denied != null ? denied : view(realm);
    }

    @PUT
    @Path("settings")
    @Consumes(MediaType.APPLICATION_JSON)
    @Produces(MediaType.APPLICATION_JSON)
    public Response update(Representation request) {
        RealmModel realm = session.getContext().getRealm();
        Response denied = checkManager(realm);
        if (denied != null) {
            return denied;
        }
        if (request == null || request.enabled == null) {
            return Response.status(Response.Status.BAD_REQUEST)
                .entity(Map.of("error", "Не указано, включена ли проверка паролей по базам утечек.")).build();
        }
        String current = String.valueOf(realm.getPasswordPolicy());
        if (PwnedPolicy.isOn(current) != request.enabled) {
            realm.setPasswordPolicy(PasswordPolicy.parse(session, PwnedPolicy.with(current, request.enabled)));
        }
        return view(realm);
    }

    /** Тело запроса. */
    public static final class Representation {
        public Boolean enabled;
    }

    private Response view(RealmModel realm) {
        Map<String, Object> body = new LinkedHashMap<>();
        body.put("enabled", PwnedPolicy.isOn(String.valueOf(realm.getPasswordPolicy())));
        body.put("available", available());
        return Response.ok(body).header("Cache-Control", "no-store").build();
    }

    private boolean available() {
        ProviderFactory<PasswordPolicyProvider> factory =
            session.getKeycloakSessionFactory().getProviderFactory(PasswordPolicyProvider.class, PwnedPolicy.ID);
        return factory instanceof PwnedPasswordPolicyProviderFactory pwned && pwned.isAvailable();
    }

    /** null — можно; иначе ответ с отказом. */
    private Response checkManager(RealmModel realm) {
        AuthResult auth;
        try {
            auth = new AppAuthManager.BearerTokenAuthenticator(session).authenticate();
        } catch (NotAuthorizedException e) {
            auth = null;
        }
        if (auth == null || auth.getUser() == null) {
            return Response.status(Response.Status.UNAUTHORIZED).build();
        }
        RoleModel role = realm.getRole(CodeSettings.MANAGE_ROLE);
        if (role == null || !auth.getUser().hasRole(role)) {
            return Response.status(Response.Status.FORBIDDEN).build();
        }
        return null;
    }
}
