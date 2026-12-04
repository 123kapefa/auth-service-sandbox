package platform.keycloak.auth;

import org.keycloak.Config;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.KeycloakSessionFactory;
import org.keycloak.services.resource.RealmResourceProvider;
import org.keycloak.services.resource.RealmResourceProviderFactory;

/** Поле номера проекта для админки: /realms/{realm}/platform-phone (PhoneSettingsResource). */
public final class PhoneSettingsResourceFactory implements RealmResourceProviderFactory {

    public static final String PROVIDER_ID = "platform-phone";

    @Override
    public RealmResourceProvider create(KeycloakSession session) {
        return new PhoneSettingsResource(session);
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
