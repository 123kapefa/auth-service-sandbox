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
 * /realms/{realm}/platform-consent — согласие на обработку персональных данных для админки (ConsentRules).
 * GET settings — настройки проекта; PUT settings — сохранить целиком (пишет атрибуты realm platform.consent.*;
 * плагин применяет их со следующего входа). Тело и ответ: {"enabled": bool, "version": "", "url": "", "text": ""}.
 * Всё — только с токеном учётки, у которой роль realm manage-sign-in (служебная учётка сервиса входа).
 */
public final class ConsentSettingsResource implements RealmResourceProvider {

    private final KeycloakSession session;

    public ConsentSettingsResource(KeycloakSession session) {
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
            return badRequest("Не указано, включено ли согласие.");
        }
        ConsentRules.Settings next = new ConsentRules.Settings(request.enabled, strip(request.version), strip(request.url),
            strip(request.text));
        String error = ConsentRules.validate(next);
        if (error != null) {
            return badRequest(error);
        }
        realm.setAttribute(ConsentRules.ENABLED, Boolean.toString(next.enabled()));
        save(realm, ConsentRules.VERSION, next.version());
        save(realm, ConsentRules.URL, next.url());
        save(realm, ConsentRules.TEXT, next.text());
        return view(realm);
    }

    /** Тело запроса. Нет поля version, url или text — они пустые. */
    public static final class Representation {
        public Boolean enabled;
        public String version;
        public String url;
        public String text;
    }

    private static void save(RealmModel realm, String name, String value) {
        if (value.isEmpty()) {
            realm.removeAttribute(name);
        } else {
            realm.setAttribute(name, value);
        }
    }

    private static String strip(String value) {
        return value == null ? "" : value.strip();
    }

    private static Response view(RealmModel realm) {
        ConsentRules.Settings settings = ConsentRules.read(realm::getAttribute);
        Map<String, Object> body = new LinkedHashMap<>();
        body.put("enabled", settings.enabled());
        body.put("version", settings.version());
        body.put("url", settings.url());
        body.put("text", settings.text());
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

    private static Response badRequest(String error) {
        return Response.status(Response.Status.BAD_REQUEST).entity(Map.of("error", error)).build();
    }
}
