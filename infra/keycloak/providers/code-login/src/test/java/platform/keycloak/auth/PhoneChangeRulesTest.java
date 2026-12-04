package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.time.Instant;
import java.util.Optional;
import java.util.Set;
import java.util.function.Predicate;

import org.junit.jupiter.api.Test;

class PhoneChangeRulesTest {

    private static final Instant NOW = Instant.parse("2026-10-06T12:00:00Z");
    private static final String CURRENT = "79990000001";

    // Коды проекта по умолчанию — «7»: звонок и SMS только на российские номера.
    private static final Predicate<String> RUSSIA_ONLY = login -> login.startsWith("7");

    private static PhoneChangeRules.Check check(String input, String changedAt, String... taken) {
        return PhoneChangeRules.check(input, CURRENT, changedAt, NOW, RUSSIA_ONLY, Set.of(taken)::contains);
    }

    @Test
    void numberOfAnotherCountry_notAllowed_unlessProjectAllowsIt() {
        assertEquals(new PhoneChangeRules.Check.CountryNotAllowed(), check("+375 29 123-45-67", null));
        assertEquals(new PhoneChangeRules.Check.Ok("375291234567"),
            PhoneChangeRules.check("+375 29 123-45-67", CURRENT, null, NOW, login -> true, login -> false));
    }

    @Test
    void lengthOfNationalPart_isCheckedByCountry() {
        // Беларусь: 9 цифр после 375 — 12 цифр всего; 11 (на цифру короче) — не номер
        assertEquals(new PhoneChangeRules.Check.Invalid(),
            PhoneChangeRules.check("37529123456", CURRENT, null, NOW, login -> true, login -> false));
        assertEquals(new PhoneChangeRules.Check.Invalid(),
            PhoneChangeRules.check("3752912345678", CURRENT, null, NOW, login -> true, login -> false));
    }

    @Test
    void sameNumber_beforeCountryCheck() {
        assertEquals(new PhoneChangeRules.Check.Same(),
            PhoneChangeRules.check("79990000001", CURRENT, null, NOW, login -> false, login -> false));
    }

    @Test
    void newFreeNumber_ok_asLogin() {
        assertEquals(new PhoneChangeRules.Check.Ok("79990000002"), check("+7 (999) 000-00-02", null));
        assertEquals(new PhoneChangeRules.Check.Ok("79990000002"), check("8 999 000 00 02", null));
    }

    @Test
    void notAPhone_invalid() {
        assertEquals(new PhoneChangeRules.Check.Invalid(), check("abc", null));
        assertEquals(new PhoneChangeRules.Check.Invalid(), check("12345", null));
    }

    @Test
    void sameNumber_rejected() {
        assertEquals(new PhoneChangeRules.Check.Same(), check("9990000001", null));
    }

    @Test
    void numberOfAnotherAccount_taken() {
        assertEquals(new PhoneChangeRules.Check.Taken(), check("79990000002", null, "79990000002"));
    }

    @Test
    void changedLessThanDayAgo_tooOften_evenBeforeNumberChecks() {
        assertEquals(new PhoneChangeRules.Check.TooOften(Instant.parse("2026-10-07T02:00:00Z")),
            check("abc", "2026-10-06T02:00:00Z"));
    }

    @Test
    void changedDayAgo_allowedAgain() {
        assertEquals(new PhoneChangeRules.Check.Ok("79990000002"), check("79990000002", "2026-10-05T12:00:00Z"));
    }

    @Test
    void brokenTimestamp_doesNotBlock() {
        assertTrue(PhoneChangeRules.nextAllowed("вчера", NOW).isEmpty());
        assertEquals(Optional.empty(), PhoneChangeRules.nextAllowed(null, NOW));
    }

    @Test
    void noCurrentPhone_anyValidNumberOk() {
        assertEquals(new PhoneChangeRules.Check.Ok("79990000001"),
            PhoneChangeRules.check("79990000001", null, null, NOW, login -> true, login -> false));
    }
}
