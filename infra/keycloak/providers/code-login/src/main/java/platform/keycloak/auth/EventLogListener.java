package platform.keycloak.auth;

import org.jboss.logging.Logger;
import org.keycloak.events.Event;
import org.keycloak.events.EventListenerProvider;
import org.keycloak.events.EventType;
import org.keycloak.events.admin.AdminEvent;

/**
 * Запись событий входа в журнал Keycloak без персональных данных (15.4). Штатный слушатель jboss-logging пишет в журнал
 * логин (телефон или почта) и IP; этот — только то, что нужно для разбора: тип, ошибка, realm, приложение, id пользователя.
 * Запись идёт в потоке запроса, поэтому несёт тот же идентификатор трассы (mdc.traceId), что и записи сервиса входа.
 * Ошибки — WARN, успешные события — DEBUG (как у штатного слушателя). Сами события с логином и IP остаются в базе Keycloak
 * (журнал входов админки, срок — eventsExpiration).
 */
final class EventLogListener implements EventListenerProvider {

    private static final Logger LOG = Logger.getLogger(EventLogListener.class);

    @Override
    public void onEvent(Event event) {
        boolean failed = event.getError() != null || event.getType() == EventType.LOGIN_ERROR;
        if (failed ? !LOG.isEnabled(Logger.Level.WARN) : !LOG.isDebugEnabled()) {
            return;
        }
        String line = format(event.getType(), event.getRealmId(), event.getClientId(), event.getUserId(), event.getError());
        if (failed) {
            LOG.warn(line);
        } else {
            LOG.debug(line);
        }
    }

    @Override
    public void onEvent(AdminEvent event, boolean includeRepresentation) {
        if (!LOG.isDebugEnabled()) {
            return;
        }
        LOG.debugf("Админ-событие Keycloak: operation=%s resource=%s realm=%s", event.getOperationType(), event.getResourceTypeAsString(), event.getRealmId());
    }

    /** Строка записи: только тип, realm, приложение, id пользователя и код ошибки — ни логина, ни IP, ни деталей. */
    static String format(EventType type, String realmId, String clientId, String userId, String error) {
        StringBuilder line = new StringBuilder("Событие Keycloak: type=").append(type).append(" realm=").append(realmId);
        if (clientId != null) {
            line.append(" client=").append(clientId);
        }
        if (userId != null) {
            line.append(" user=").append(userId);
        }
        if (error != null) {
            line.append(" error=").append(error);
        }
        return line.toString();
    }

    @Override
    public void close() {
        // ресурсов нет
    }
}
