package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;

import java.util.HashMap;
import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;

/** 19.2: logout_token входа сотрудников принимается только настоящий, свежий и для этого проекта. */
class StaffLogoutRulesTest {

    private static final String ISSUER = "https://id.example/realms/staff";
    private static final long NOW = 1_800_000_000L;

    private static Map<String, Object> good() {
        Map<String, Object> claims = new HashMap<>();
        claims.put("iss", ISSUER);
        claims.put("aud", "shop-broker");
        claims.put("iat", NOW - 5);
        claims.put("sub", "user-1");
        claims.put("sid", "s1");
        claims.put("events", Map.of(StaffLogoutRules.EVENT, Map.of()));
        return claims;
    }

    private static String reject(Map<String, Object> claims) {
        return StaffLogoutRules.reject(claims, ISSUER, "shop-broker", NOW);
    }

    @Test
    void acceptsValidToken() {
        assertNull(reject(good()));
    }

    @Test
    void acceptsAudienceList() {
        Map<String, Object> claims = good();
        claims.put("aud", List.of("other", "shop-broker"));
        assertNull(reject(claims));
    }

    @Test
    void rejectsForeignIssuerAndAudience() {
        Map<String, Object> claims = good();
        claims.put("iss", "https://evil.example/realms/staff");
        assertNotNull(reject(claims));
        claims = good();
        claims.put("aud", "other-project-broker");
        assertNotNull(reject(claims));
    }

    @Test
    void rejectsMissingEventNonceAndSubject() {
        Map<String, Object> claims = good();
        claims.put("events", Map.of());
        assertNotNull(reject(claims));
        claims = good();
        claims.put("nonce", "x");
        assertNotNull(reject(claims));
        claims = good();
        claims.remove("sub");
        assertNotNull(reject(claims));
    }

    @Test
    void rejectsStaleAndFutureTokens() {
        Map<String, Object> claims = good();
        claims.put("iat", NOW - StaffLogoutRules.MAX_AGE_SECONDS - 1);
        assertNotNull(reject(claims));
        claims.put("iat", NOW + StaffLogoutRules.MAX_FUTURE_SECONDS + 1);
        assertNotNull(reject(claims));
    }

    @Test
    void rejectsWhenProviderIsNotConfigured() {
        assertEquals("провайдер staff настроен не полностью (нет issuer или clientId)", StaffLogoutRules.reject(good(), null, "shop-broker", NOW));
        assertNotNull(StaffLogoutRules.reject(good(), ISSUER, " ", NOW));
    }
}
