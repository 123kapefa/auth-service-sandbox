package platform.keycloak.auth;

import java.util.List;
import java.util.Map;

import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.NotAuthorizedException;
import jakarta.ws.rs.PUT;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.Response;

import org.keycloak.authentication.Authenticator;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.RealmModel;
import org.keycloak.models.RoleModel;
import org.keycloak.services.managers.AppAuthManager;
import org.keycloak.services.managers.AuthenticationManager.AuthResult;
import org.keycloak.services.resource.RealmResourceProvider;

/**
 * /realms/{realm}/platform-phone — поле номера проекта для админки («Вход и коды», PhoneSettings).
 * GET settings — страна по умолчанию, страны, которые принимает проект (по списку стран кодов), и вся таблица стран;
 * PUT settings {"defaultCountry": "RU"} — выбрать страну по умолчанию (атрибут realm platform.phone.default-country).
 * Только с токеном учётки с ролью realm manage-sign-in (служебная учётка сервиса входа). Страница входа читает то же через
 * platform-branding (поле phone) — без токена.
 */
public final class PhoneSettingsResource implements RealmResourceProvider {

    private final KeycloakSession session;

    public PhoneSettingsResource(KeycloakSession session) {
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
    public Response update(PhoneSettings.Representation settings) {
        RealmModel realm = session.getContext().getRealm();
        Response denied = checkManager(realm);
        if (denied != null) {
            return denied;
        }
        String error = PhoneSettings.validate(settings);
        if (error != null) {
            return Response.status(Response.Status.BAD_REQUEST).entity(Map.of("error", error)).build();
        }
        realm.setAttribute(PhoneSettings.ATTRIBUTE_DEFAULT_COUNTRY, settings.defaultCountry);
        return view(realm);
    }

    /** Страны кодов проекта (platform.codes.countries поверх настроек сервера) — разрешённые страны поля номера. */
    static List<String> codeCountries(KeycloakSession session, RealmModel realm) {
        CodeLoginAuthenticatorFactory factory = (CodeLoginAuthenticatorFactory) session.getKeycloakSessionFactory()
            .getProviderFactory(Authenticator.class, CodeLoginAuthenticatorFactory.PROVIDER_ID);
        return factory.policy(realm).countries();
    }

    private Response view(RealmModel realm) {
        Map<String, Object> body = PhoneSettings.adminView(
            realm.getAttribute(PhoneSettings.ATTRIBUTE_DEFAULT_COUNTRY), codeCountries(session, realm));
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
