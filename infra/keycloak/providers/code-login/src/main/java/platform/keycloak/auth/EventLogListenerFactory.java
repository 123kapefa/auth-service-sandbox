package platform.keycloak.auth;

import org.keycloak.Config;
import org.keycloak.events.EventListenerProvider;
import org.keycloak.events.EventListenerProviderFactory;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.KeycloakSessionFactory;

/** Слушатель событий «platform-event-log» вместо штатного jboss-logging: журнал без логинов и IP (см. EventLogListener). */
public final class EventLogListenerFactory implements EventListenerProviderFactory {

    public static final String PROVIDER_ID = "platform-event-log";

    @Override
    public String getId() {
        return PROVIDER_ID;
    }

    @Override
    public EventListenerProvider create(KeycloakSession session) {
        return new EventLogListener();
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
