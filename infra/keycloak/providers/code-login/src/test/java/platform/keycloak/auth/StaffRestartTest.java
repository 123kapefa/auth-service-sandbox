package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import org.junit.jupiter.api.Test;

class StaffRestartTest {

    @Test
    void requested_onlyForExactMarker() {
        assertTrue(StaffRestart.requested("1"));
        assertFalse(StaffRestart.requested(null));
        assertFalse(StaffRestart.requested(""));
        assertFalse(StaffRestart.requested("true"));
    }
}
