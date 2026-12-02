package platform.keycloak.auth;

import org.keycloak.Config;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.KeycloakSessionFactory;
import org.keycloak.services.resource.RealmResourceProvider;
import org.keycloak.services.resource.RealmResourceProviderFactory;

/** Проверка паролей по базам утечек для админки: /realms/{realm}/platform-pwned (PwnedSettingsResource). */
public final class PwnedSettingsResourceFactory implements RealmResourceProviderFactory {

    public static final String PROVIDER_ID = "platform-pwned";

    @Override
    public RealmResourceProvider create(KeycloakSession session) {
        return new PwnedSettingsResource(session);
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
