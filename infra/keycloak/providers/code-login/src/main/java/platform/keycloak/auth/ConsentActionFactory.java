package platform.keycloak.auth;

import java.time.Clock;

import org.keycloak.Config;
import org.keycloak.authentication.RequiredActionFactory;
import org.keycloak.authentication.RequiredActionProvider;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.KeycloakSessionFactory;

/** Согласие на обработку персональных данных при входе (см. ConsentAction). */
public final class ConsentActionFactory implements RequiredActionFactory {

    public static final String PROVIDER_ID = "platform-consent";

    @Override
    public String getId() {
        return PROVIDER_ID;
    }

    @Override
    public String getDisplayText() {
        return "Sandbox: согласие на обработку персональных данных";
    }

    @Override
    public RequiredActionProvider create(KeycloakSession session) {
        return new ConsentAction(Clock.systemUTC());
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
