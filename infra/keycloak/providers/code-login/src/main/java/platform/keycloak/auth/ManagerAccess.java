package platform.keycloak.auth;

import jakarta.ws.rs.NotAuthorizedException;
import jakarta.ws.rs.core.Response;

import org.keycloak.models.KeycloakSession;
import org.keycloak.models.RealmModel;
import org.keycloak.models.RoleModel;
import org.keycloak.services.managers.AppAuthManager;
import org.keycloak.services.managers.AuthenticationManager.AuthResult;

/** Доступ к настройкам платформы в Keycloak: токен учётки (служебной учётки сервиса входа) с нужной ролью realm. */
final class ManagerAccess {

    private ManagerAccess() {
    }

    /** null — можно; иначе ответ с отказом: 401 без действующего токена, 403 без роли. */
    static Response check(KeycloakSession session, RealmModel realm, String roleName) {
        AuthResult auth;
        try {
            auth = new AppAuthManager.BearerTokenAuthenticator(session).authenticate();
        } catch (NotAuthorizedException e) {
            auth = null;
        }
        if (auth == null || auth.getUser() == null) {
            return Response.status(Response.Status.UNAUTHORIZED).build();
        }
        RoleModel role = realm.getRole(roleName);
        if (role == null || !auth.getUser().hasRole(role)) {
            return Response.status(Response.Status.FORBIDDEN).build();
        }
        return null;
    }
}
