package platform.keycloak.auth;

import org.keycloak.Config;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.KeycloakSessionFactory;
import org.keycloak.services.resource.RealmResourceProvider;
import org.keycloak.services.resource.RealmResourceProviderFactory;

/** Настройка «второй фактор для ролей с правами управления» для админки: /realms/{realm}/platform-admin-mfa (AdminSecondFactorSettingsResource). */
public final class AdminSecondFactorSettingsResourceFactory implements RealmResourceProviderFactory {

    public static final String PROVIDER_ID = "platform-admin-mfa";

    @Override
    public RealmResourceProvider create(KeycloakSession session) {
        return new AdminSecondFactorSettingsResource(session);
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
