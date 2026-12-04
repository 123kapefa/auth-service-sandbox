package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.time.Instant;
import java.time.LocalDate;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.concurrent.Callable;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.stream.IntStream;

import org.junit.jupiter.api.Test;

class CodeLimitStoreTest {

    private static final Instant NOW = Instant.parse("2026-10-07T12:10:00Z");
    private static final LocalDate TODAY = LocalDate.of(2026, 10, 7);
    private static final CodeLimitPolicy POLICY = CodeLimitPolicy.DEFAULTS;

    private final CodeLimitStore store = new CodeLimitStore(new MemorySingleUseObjects(), "realm");

    @Test
    void reserve_concurrentSendsToOneNumber_stopAtHourlyLimit() throws Exception {
        CodeTarget target = CodeTarget.parse("+79001234567").orElseThrow();
        ExecutorService pool = Executors.newFixedThreadPool(16);
        try {
            // Разные IP: держит лимит на номер, а не на IP.
            List<Callable<Boolean>> tasks = IntStream.range(0, 100)
                .<Callable<Boolean>>mapToObj(i -> () -> store.reserve(target, "10.0.0." + i, null, POLICY, NOW) == null)
                .toList();
            long granted = 0;
            for (Future<Boolean> result : pool.invokeAll(tasks)) {
                if (result.get()) {
                    granted++;
                }
            }
            assertEquals(POLICY.targetPerHour(), granted);
        } finally {
            pool.shutdownNow();
        }
    }

    @Test
    void reserve_limitAbove200_stillHolds() {
        CodeLimitPolicy policy = new CodeLimitPolicy(POLICY.cooldowns(), 100, 1000, 500, POLICY.rangePerHour(),
            POLICY.rangeDigits(), POLICY.captchaAfter(), POLICY.countries(), POLICY.dailyBudget(), POLICY.smsCost(),
            POLICY.callCost(), POLICY.phoneChannels(), POLICY.budgetAlertPercent(), POLICY.zone());
        int granted = 0;
        for (int i = 0; i < 600; i++) {
            CodeTarget target = CodeTarget.parse("user" + i + "@example.com").orElseThrow();
            if (store.reserve(target, "10.0.0.1", null, policy, NOW) == null) {
                granted++;
            }
        }
        assertEquals(500, granted);
    }

    @Test
    void linkKeys_areSeparateFromLoginKeys() {
        CodeTarget target = CodeTarget.parse("anna@sandbox.test").orElseThrow();
        String login = CodeLimitStore.targetKey("realm", CodeLimitStore.SHARED, target);
        String link = CodeLimitStore.targetKey("realm", CodeLimitStore.LINK, target);
        assertTrue(link.contains(":link:target:"));
        assertFalse(login.contains("link:"));
        assertFalse(login.equals(link));
        assertFalse(CodeLimitStore.ipKey("realm", CodeLimitStore.SHARED, "10.0.0.1")
            .equals(CodeLimitStore.ipKey("realm", CodeLimitStore.LINK, "10.0.0.1")));
        assertFalse(CodeLimitStore.rangeKey("realm", CodeLimitStore.SHARED, "7900")
            .equals(CodeLimitStore.rangeKey("realm", CodeLimitStore.LINK, "7900")));
    }

    @Test
    void reserve_linkQuota_isNotSharedWithLogin() {
        MemorySingleUseObjects memory = new MemorySingleUseObjects();
        CodeLimitStore login = new CodeLimitStore(memory, "realm");
        CodeLimitStore link = new CodeLimitStore(memory, "realm", CodeLimitStore.LINK);
        CodeTarget target = CodeTarget.parse("anna@sandbox.test").orElseThrow();
        // Тот, кто управляет внешним аккаунтом, выбирает квоту входа по коду на эту почту целиком...
        for (int i = 0; i < POLICY.targetPerHour(); i++) {
            assertNull(login.reserve(target, "10.0.0." + i, null, POLICY, NOW));
        }
        assertNotNull(login.reserve(target, "10.0.1.1", null, POLICY, NOW));
        // ...но привязка владельца не страдает, и наоборот: её квота своя.
        assertNull(link.reserve(target, "10.0.1.1", null, POLICY, NOW));
        for (int i = 1; i < POLICY.targetPerHour(); i++) {
            assertNull(link.reserve(target, "10.0.2." + i, null, POLICY, NOW));
        }
        assertNotNull(link.reserve(target, "10.0.2.99", null, POLICY, NOW));
        // История отправок (капча, паузы) — тоже раздельная.
        link.recordSend(target, "10.0.3.1", null, null, 0, 0, TODAY, NOW, spent -> 0);
        assertEquals(0, login.usage(target, "10.0.3.1", null, TODAY).target().sentAt().size());
        assertEquals(1, link.usage(target, "10.0.3.1", null, TODAY).target().sentAt().size());
    }

    @Test
    void reserve_refusal_tellsWhichLimitAndWhenFree() {
        CodeTarget target = CodeTarget.parse("+79001234567").orElseThrow();
        for (int i = 0; i < POLICY.targetPerHour(); i++) {
            assertNull(store.reserve(target, "10.0.0." + i, null, POLICY, NOW));
        }

        CodeLimits.Decision.Limited limited = store.reserve(target, "10.0.0.99", null, POLICY, NOW);

        assertNotNull(limited);
        assertEquals("target-per-hour", limited.limit());
        assertEquals(50 * 60 + 1, limited.retryAfterSeconds());
    }

    @Test
    void reserveSpend_concurrentSms_stayWithinBudget() throws Exception {
        // Бюджет на 10 SMS.
        CodeLimitPolicy policy = new CodeLimitPolicy(POLICY.cooldowns(), POLICY.targetPerHour(), POLICY.targetPerDay(),
            POLICY.ipPerHour(), POLICY.rangePerHour(), POLICY.rangeDigits(), POLICY.captchaAfter(), POLICY.countries(),
            POLICY.smsCost() * 10, POLICY.smsCost(), POLICY.callCost(), POLICY.phoneChannels(), POLICY.budgetAlertPercent(),
            POLICY.zone());
        ExecutorService pool = Executors.newFixedThreadPool(16);
        try {
            List<Callable<Boolean>> tasks = IntStream.range(0, 100)
                .<Callable<Boolean>>mapToObj(i -> () -> store.reserveSpend(CodeDelivery.SMS, policy, TODAY, new ArrayList<>()))
                .toList();
            long granted = 0;
            for (Future<Boolean> result : pool.invokeAll(tasks)) {
                if (result.get()) {
                    granted++;
                }
            }
            assertEquals(10, granted);
            assertEquals(policy.dailyBudget(), store.spent(TODAY, policy));
        } finally {
            pool.shutdownNow();
        }
    }

    @Test
    void release_returnsSpendOfFailedSend() {
        List<Map.Entry<String, Integer>> claimed = new ArrayList<>();
        assertTrue(store.reserveSpend(CodeDelivery.SMS, POLICY, TODAY, claimed));
        assertEquals(POLICY.smsCost(), store.spent(TODAY, POLICY));

        store.release(claimed);

        assertEquals(0, store.spent(TODAY, POLICY));
    }

    @Test
    void claimAlert_onlyOncePerThreshold() {
        assertTrue(store.claimAlert(TODAY, 80));
        assertFalse(store.claimAlert(TODAY, 80));
        assertTrue(store.claimAlert(TODAY, 100));
    }
}
