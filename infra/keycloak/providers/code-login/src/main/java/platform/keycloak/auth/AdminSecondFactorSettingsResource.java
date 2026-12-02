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
import org.keycloak.models.RealmModel;
import org.keycloak.models.RoleModel;
import org.keycloak.services.managers.AppAuthManager;
import org.keycloak.services.managers.AuthenticationManager.AuthResult;
import org.keycloak.services.resource.RealmResourceProvider;

/**
 * /realms/{realm}/platform-admin-mfa — «второй фактор обязателен для ролей с правами управления» (AdminSecondFactorRules).
 * GET settings — настройка проекта; PUT settings — сохранить (пишет атрибут realm platform.mfa.admin-required;
 * плагин применяет его со следующего входа). Тело и ответ: {"enabled": bool}.
 * Всё — только с токеном учётки, у которой роль realm manage-sign-in (служебная учётка сервиса входа).
 */
public final class AdminSecondFactorSettingsResource implements RealmResourceProvider {

    private final KeycloakSession session;

    public AdminSecondFactorSettingsResource(KeycloakSession session) {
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
        if (denied != null) {
            return denied;
        }
        return view(realm);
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
                .entity(Map.of("error", "Не указано, включено ли требование.")).build();
        }
        if (request.enabled) {
            realm.setAttribute(AdminSecondFactorRules.ENABLED, "true");
        } else {
            realm.removeAttribute(AdminSecondFactorRules.ENABLED);
        }
        return view(realm);
    }

    /** Тело запроса. */
    public static final class Representation {
        public Boolean enabled;
    }

    private static Response view(RealmModel realm) {
        Map<String, Object> body = new LinkedHashMap<>();
        body.put("enabled", AdminSecondFactorRules.enabled(realm::getAttribute));
        return Response.ok(body).header("Cache-Control", "no-store").build();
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
