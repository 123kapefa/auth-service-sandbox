package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;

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

    // 20.2: по состоянию staff после выхода, а не по содержимому сообщения.
    @Test
    void scope_noLiveStaffSessionsOrUnknown_isAll() {
        assertEquals(StaffLogoutRules.Scope.ALL, StaffLogoutRules.scope(true, 0), "блокировка, «выйти везде», единственное устройство");
        assertEquals(StaffLogoutRules.Scope.ALL, StaffLogoutRules.scope(false, 3), "рабочий аккаунт не найден — не знаем состояние");
        assertEquals(StaffLogoutRules.Scope.ALL, StaffLogoutRules.scope(false, 0));
    }

    @Test
    void scope_otherStaffSessionsAlive_closesOnlyDeadLinks() {
        assertEquals(StaffLogoutRules.Scope.DEAD_LINKS, StaffLogoutRules.scope(true, 1));
        assertEquals(StaffLogoutRules.Scope.DEAD_LINKS, StaffLogoutRules.scope(true, 5));
    }

    @Test
    void closeWhenDeadLink_closesOnlyLinkedSessionsWhoseStaffSessionIsGone() {
        Set<String> alive = Set.of("8c85c5ab");
        assertTrue(StaffLogoutRules.closeWhenDeadLink("staff.25a21100", alive::contains), "связанная сессия staff мертва");
        assertFalse(StaffLogoutRules.closeWhenDeadLink("staff.8c85c5ab", alive::contains), "другое устройство живо");
        assertFalse(StaffLogoutRules.closeWhenDeadLink(null, alive::contains), "сессия мимо входа сотрудников");
        assertFalse(StaffLogoutRules.closeWhenDeadLink("yandex.25a21100", alive::contains), "другой провайдер");
        assertFalse(StaffLogoutRules.closeWhenDeadLink("staff.", alive::contains), "пустой идентификатор");
        assertFalse(StaffLogoutRules.closeWhenDeadLink("staff", alive::contains));
    }
}
