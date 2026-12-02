package platform.keycloak.auth;

import org.keycloak.Config;
import org.keycloak.authentication.RequiredActionFactory;
import org.keycloak.authentication.RequiredActionProvider;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.KeycloakSessionFactory;

/** Второй фактор для ролей с правами управления (см. AdminSecondFactorAction). */
public final class AdminSecondFactorActionFactory implements RequiredActionFactory {

    public static final String PROVIDER_ID = "platform-admin-second-factor";

    @Override
    public String getId() {
        return PROVIDER_ID;
    }

    @Override
    public String getDisplayText() {
        return "Sandbox: второй фактор для ролей с правами управления";
    }

    @Override
    public RequiredActionProvider create(KeycloakSession session) {
        return new AdminSecondFactorAction();
    }

    @Override
    public void init(Config.Scope config) {
        // настроек нет
    }

    @Override
    public void postInit(KeycloakSessionFactory factory) {
        // нечего
    }

    @Override
    public void close() {
        // ресурсов нет
    }
}
