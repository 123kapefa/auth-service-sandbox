package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;

import java.util.HashMap;
import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;

class ServiceRoleClaimTest {

    @Test
    void emptyRoleWhenProjectSetNone() {
        Map<String, Object> claims = new HashMap<>();
        AppRolesMapper.keepServiceRole(claims);
        assertEquals(List.of(), claims.get("role"));
    }

    @Test
    void projectRoleSetEarlierIsKept() {
        // Маппер проекта (hardcoded claim) отработал раньше этого — его роль остаётся.
        Map<String, Object> claims = new HashMap<>(Map.of("role", "platform-service"));
        AppRolesMapper.keepServiceRole(claims);
        assertEquals("platform-service", claims.get("role"));
    }
}
