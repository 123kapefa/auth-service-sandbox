package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;

import org.junit.jupiter.api.Test;
import org.keycloak.events.EventType;

class EventLogListenerTest {

    @Test
    void lineHasTypeRealmClientUserAndError() {
        String line = EventLogListener.format(EventType.REFRESH_TOKEN_ERROR, "sandbox", "sandbox-bff", "u-1", "invalid_token");

        assertEquals("Событие Keycloak: type=REFRESH_TOKEN_ERROR realm=sandbox client=sandbox-bff user=u-1 error=invalid_token", line);
    }

    @Test
    void emptyPartsAreSkipped() {
        String line = EventLogListener.format(EventType.LOGIN_ERROR, "sandbox", null, null, "user_not_found");

        assertEquals("Событие Keycloak: type=LOGIN_ERROR realm=sandbox error=user_not_found", line);
        assertFalse(line.contains("user="));
    }
}
