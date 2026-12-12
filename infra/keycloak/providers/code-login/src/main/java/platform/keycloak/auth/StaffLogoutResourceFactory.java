package platform.keycloak.auth;

import org.keycloak.Config;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.KeycloakSessionFactory;
import org.keycloak.services.resource.RealmResourceProvider;
import org.keycloak.services.resource.RealmResourceProviderFactory;

/** Приём back-channel logout от входа сотрудников: /realms/{realm}/platform-staff-logout (StaffLogoutResource). */
public final class StaffLogoutResourceFactory implements RealmResourceProviderFactory {

    public static final String PROVIDER_ID = "platform-staff-logout";

    @Override
    public RealmResourceProvider create(KeycloakSession session) {
        return new StaffLogoutResource(session);
    }

    @Override
    public void init(Config.Scope config) {
    }

    @Override
    public void postInit(KeycloakSessionFactory factory) {
    }

    @Override
    public void close() {
    }

    @Override
    public String getId() {
        return PROVIDER_ID;
    }
}
