package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;

import java.io.IOException;
import java.time.Clock;
import java.time.Duration;

import io.micrometer.core.instrument.simple.SimpleMeterRegistry;
import org.junit.jupiter.api.Test;
import org.keycloak.policy.PolicyError;

/** Политика platformPwned: утёкший пароль — отказ с ключом сообщения, чистый и сбой сервиса — принят, выключено — не проверяется; метрики по итогам. */
class PwnedPasswordPolicyProviderTest {

    private static final String LEAKED_SUFFIX = "1E4C9B93F3F0682250B6CF8331B7EE68FD8"; // SHA-1 «password» без префикса 5BAA6

    private final SimpleMeterRegistry registry = new SimpleMeterRegistry();
    private final CodeMetrics metrics = new CodeMetrics(registry);

    private PwnedPasswordPolicyProvider provider(PwnedPasswords.Source source) {
        PwnedPasswords checker = source == null ? null : new PwnedPasswords(source, Clock.systemUTC(), Duration.ofMinutes(10), 10);
        return new PwnedPasswordPolicyProvider(null, checker, metrics);
    }

    private double count(String result) {
        return registry.get("platform_pwned_checks").tag("realm", "").tag("result", result).counter().count();
    }

    @Test
    void leakedPassword_Rejected_WithThemeMessageKey() {
        PolicyError error = provider(prefix -> LEAKED_SUFFIX + ":10\r\n").validate(null, null, "password");

        assertNotNull(error);
        assertEquals("invalidPasswordPwnedMessage", error.getMessage());
        assertEquals(1, count("checked_pwned"));
    }

    @Test
    void cleanPassword_Accepted() {
        assertNull(provider(prefix -> "0000000000000000000000000000000000A:3\r\n").validate(null, null, "password"));
        assertEquals(1, count("checked_clean"));
    }

    @Test
    void serviceFailure_Accepted_CountedAsError() {
        assertNull(provider(prefix -> {
            throw new IOException("timeout");
        }).validate(null, null, "password"));
        assertEquals(1, count("error"));
    }

    @Test
    void switchedOff_NothingChecked() {
        assertNull(provider(null).validate(null, null, "password"));
        assertEquals(0, registry.getMeters().size());
    }

    @Test
    void emptyPassword_NotChecked() {
        PwnedPasswordPolicyProvider provider = provider(prefix -> {
            throw new AssertionError("пустой пароль наружу не уходит");
        });

        assertNull(provider.validate(null, null, ""));
        assertNull(provider.validate(null, null, null));
    }

    @Test
    void parseConfig_DefaultsToOn() {
        assertEquals("on", provider(null).parseConfig(null));
        assertEquals("on", provider(null).parseConfig(" "));
        assertEquals("on", provider(null).parseConfig("on"));
    }

    @Test
    void serviceFailure_ThenPause_NextPasswordsAcceptedWithoutCallingService_AllCountedAsError() {
        int[] calls = {0};
        PwnedPasswordPolicyProvider provider = provider(prefix -> {
            calls[0]++;
            throw new PwnedPasswords.Failure("timeout");
        });

        for (int i = 0; i < 5; i++) {
            assertNull(provider.validate(null, null, "password" + i));
        }

        assertEquals(1, calls[0]);
        assertEquals(5, count("error"));
    }
}
