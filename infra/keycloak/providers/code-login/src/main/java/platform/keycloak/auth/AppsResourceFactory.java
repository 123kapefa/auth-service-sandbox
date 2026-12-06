package platform.keycloak.auth;

import org.keycloak.Config;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.KeycloakSessionFactory;
import org.keycloak.services.resource.RealmResourceProvider;
import org.keycloak.services.resource.RealmResourceProviderFactory;

/** Приложения проекта из админки: /realms/{realm}/platform-apps (AppsResource, ADR 0036). */
public final class AppsResourceFactory implements RealmResourceProviderFactory {

    public static final String PROVIDER_ID = "platform-apps";

    @Override
    public RealmResourceProvider create(KeycloakSession session) {
        return new AppsResource(session);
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
