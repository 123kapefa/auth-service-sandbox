package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.IOException;
import java.time.Clock;
import java.time.Duration;
import java.time.Instant;
import java.time.ZoneOffset;
import java.util.ArrayList;
import java.util.List;

import org.junit.jupiter.api.Test;

/** Проверка пароля по базе утечек: хеш и префикс, разбор ответа, порог, кэш, сбой сервиса = пароль принят. */
class PwnedPasswordsTest {

    // SHA-1 от «password» — общеизвестный пример: 5BAA61E4C9B93F3F0682250B6CF8331B7EE68FD8.
    private static final String LEAKED = "password";
    private static final String LEAKED_PREFIX = "5BAA6";
    private static final String LEAKED_SUFFIX = "1E4C9B93F3F0682250B6CF8331B7EE68FD8";
    private static final String OTHER_SUFFIX = "0000000000000000000000000000000000A";

    private final List<String> asked = new ArrayList<>();
    private String body = LEAKED_SUFFIX + ":3730471\r\n" + OTHER_SUFFIX + ":2\r\n";
    private IOException failure;
    private long now = 1_000_000;

    private final Clock clock = new Clock() {
        @Override
        public java.time.ZoneId getZone() {
            return ZoneOffset.UTC;
        }

        @Override
        public Clock withZone(java.time.ZoneId zone) {
            return this;
        }

        @Override
        public Instant instant() {
            return Instant.ofEpochMilli(now);
        }
    };

    private PwnedPasswords checker() {
        return new PwnedPasswords(prefix -> {
            asked.add(prefix);
            if (failure != null) {
                throw failure;
            }
            return body;
        }, clock, Duration.ofMinutes(10), 1000);
    }

    @Test
    void sha1_IsUpperCaseHex_AndOnlyFiveCharactersGoOut() {
        assertEquals(LEAKED_PREFIX + LEAKED_SUFFIX, PwnedPasswords.sha1(LEAKED));

        checker().check(LEAKED);

        assertEquals(List.of(LEAKED_PREFIX), asked);
    }

    @Test
    void sha1_Utf8() {
        assertEquals(40, PwnedPasswords.sha1("Пароль-ё").length());
    }

    @Test
    void check_LeakedPassword_Pwned() {
        assertEquals(PwnedPasswords.Result.PWNED, checker().check(LEAKED));
    }

    @Test
    void check_OtherPasswordWithSamePrefixList_Clean() {
        body = OTHER_SUFFIX + ":2\n";

        assertEquals(PwnedPasswords.Result.CLEAN, checker().check(LEAKED));
    }

    @Test
    void parse_PaddingLinesWithZeroAreNotLeaks() throws IOException {
        assertEquals(LEAKED_SUFFIX, PwnedPasswords.parse(OTHER_SUFFIX + ":0\r\n" + LEAKED_SUFFIX + ":1\r\n"));
    }

    @Test
    void check_PaddingOnlyForThisHash_Clean() {
        body = LEAKED_SUFFIX + ":0\r\n" + OTHER_SUFFIX + ":0";

        assertEquals(PwnedPasswords.Result.CLEAN, checker().check(LEAKED));
    }

    @Test
    void parse_EmptyAnswer_NothingLeaked() throws IOException {
        assertEquals("", PwnedPasswords.parse(""));
    }

    @Test
    void parse_LowerCaseAndSpaces_Accepted() throws IOException {
        assertEquals(LEAKED_SUFFIX, PwnedPasswords.parse("  " + LEAKED_SUFFIX.toLowerCase() + ":7 \n"));
    }

    @Test
    void parse_GarbageLine_IsAnError() {
        assertThrows(IOException.class, () -> PwnedPasswords.parse("<html>Bad gateway</html>"));
        assertThrows(IOException.class, () -> PwnedPasswords.parse(LEAKED_SUFFIX + ":abc"));
        assertThrows(IOException.class, () -> PwnedPasswords.parse("ABC:1"));
    }

    @Test
    void check_ServiceFailure_Error_NotCached() {
        failure = new IOException("connection refused");
        PwnedPasswords checker = checker();

        assertEquals(PwnedPasswords.Result.ERROR, checker.check(LEAKED));
        assertEquals(PwnedPasswords.Result.ERROR, checker.check(LEAKED)); // пауза: сервис не вызывается
        assertEquals(1, asked.size());

        failure = null;
        now += PwnedPasswords.FAILURE_PAUSE.toMillis() + 1;
        assertEquals(PwnedPasswords.Result.PWNED, checker.check(LEAKED));
    }

    @Test
    void check_GarbageAnswer_Error() {
        body = "not a list";

        assertEquals(PwnedPasswords.Result.ERROR, checker().check(LEAKED));
    }

    @Test
    void check_RuntimeFailure_Error() {
        PwnedPasswords checker = new PwnedPasswords(prefix -> {
            throw new IllegalStateException("boom");
        }, clock, Duration.ofMinutes(10), 10);

        assertEquals(PwnedPasswords.Result.ERROR, checker.check(LEAKED));
    }

    @Test
    void check_SamePrefixAskedOnce_UntilTtlPasses() {
        PwnedPasswords checker = checker();

        checker.check(LEAKED);
        checker.check(LEAKED);
        now += Duration.ofMinutes(9).toMillis();
        checker.check(LEAKED);
        assertEquals(1, asked.size());

        now += Duration.ofMinutes(2).toMillis();
        checker.check(LEAKED);
        assertEquals(2, asked.size());
    }

    @Test
    void check_CacheKeepsAtMostGivenPrefixes() {
        PwnedPasswords checker = new PwnedPasswords(prefix -> {
            asked.add(prefix);
            return "";
        }, clock, Duration.ofMinutes(10), 2);

        checker.check("a1");
        checker.check("b2");
        checker.check("c3");
        int before = asked.size();
        checker.check("a1");

        assertEquals(before + 1, asked.size(), "самый старый префикс вытеснен и спрашивается заново");
    }

    // ───────────────────────────── предохранитель ─────────────────────────────

    @Test
    void failure_PausesService_NextChecksAcceptWithoutCalling_ThenRetriesAfterPause() {
        failure = new PwnedPasswords.Failure("http_5xx");
        PwnedPasswords checker = checker();

        assertEquals(PwnedPasswords.Result.ERROR, checker.check("first"));
        assertEquals(1, asked.size());
        for (int i = 0; i < 20; i++) {
            assertEquals(PwnedPasswords.Result.ERROR, checker.check("other" + i)); // сразу принимается, сервис не вызывается
        }
        assertEquals(1, asked.size());

        now += Duration.ofSeconds(59).toMillis();
        assertEquals(PwnedPasswords.Result.ERROR, checker.check("still-paused"));
        assertEquals(1, asked.size());

        now += Duration.ofSeconds(2).toMillis(); // 61 с после сбоя
        failure = null;
        assertEquals(PwnedPasswords.Result.PWNED, checker.check(LEAKED));
        assertEquals(2, asked.size());
    }

    @Test
    void failure_WarnedOncePerPause_NotPerCheck() {
        failure = new PwnedPasswords.Failure("timeout");
        PwnedPasswords checker = checker();

        for (int i = 0; i < 50; i++) {
            checker.check("p" + i);
        }
        assertEquals(1, checker.warnings.get());

        now += PwnedPasswords.FAILURE_PAUSE.toMillis() + 1; // пауза прошла, сервис опять не отвечает — новый WARN
        checker.check("again");
        assertEquals(2, checker.warnings.get());
    }

    @Test
    void failure_CachedPrefixStillAnsweredDuringPause() {
        PwnedPasswords checker = checker();
        assertEquals(PwnedPasswords.Result.PWNED, checker.check(LEAKED)); // кэш заполнен
        failure = new PwnedPasswords.Failure("io_error");
        assertEquals(PwnedPasswords.Result.ERROR, checker.check("some-other-password")); // пауза началась
        int before = asked.size();

        assertEquals(PwnedPasswords.Result.PWNED, checker.check(LEAKED));

        assertEquals(before, asked.size());
    }

    @Test
    void failure_ManyThreadsAtOnce_OneWarning() throws Exception {
        PwnedPasswords checker = new PwnedPasswords(prefix -> {
            try {
                Thread.sleep(50);
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
            }
            throw new PwnedPasswords.Failure("timeout");
        }, clock, Duration.ofMinutes(10), 100);
        java.util.concurrent.ExecutorService pool = java.util.concurrent.Executors.newFixedThreadPool(8);
        try {
            List<java.util.concurrent.Future<PwnedPasswords.Result>> results = new ArrayList<>();
            for (int i = 0; i < 32; i++) {
                String password = "pw" + i;
                results.add(pool.submit(() -> checker.check(password)));
            }
            for (java.util.concurrent.Future<PwnedPasswords.Result> result : results) {
                assertEquals(PwnedPasswords.Result.ERROR, result.get());
            }
        } finally {
            pool.shutdownNow();
        }
        assertEquals(1, checker.warnings.get());
    }

    @Test
    void reason_Codes() {
        assertEquals("http_429", PwnedPasswords.reason(new PwnedPasswords.Failure("http_429")));
        assertEquals("timeout", PwnedPasswords.reason(new java.net.http.HttpTimeoutException("x")));
        assertEquals("bad_response", PwnedPasswords.reason(new PwnedPasswords.BadResponse("мусор")));
        assertEquals("io_error", PwnedPasswords.reason(new IOException("reset")));
        assertEquals("bad_response", PwnedPasswords.reason(new IllegalStateException("boom")));
    }

    @Test
    void reason_GarbageAnswerIsBadResponse() {
        try {
            PwnedPasswords.parse("<html>");
        } catch (IOException e) {
            assertEquals("bad_response", PwnedPasswords.reason(e));
            return;
        }
        throw new AssertionError("ожидали ошибку разбора");
    }

    // ───────────────────────────── адрес ─────────────────────────────

    @Test
    void isValidUrl_OnlyHttpOrHttpsWithHost() {
        assertTrue(PwnedPasswords.isValidUrl("https://api.pwnedpasswords.com"));
        assertTrue(PwnedPasswords.isValidUrl("http://pwned-stub:8191"));
        assertFalse(PwnedPasswords.isValidUrl("false"));
        assertFalse(PwnedPasswords.isValidUrl("none"));
        assertFalse(PwnedPasswords.isValidUrl("htps://api.pwnedpasswords.com"));
        assertFalse(PwnedPasswords.isValidUrl("api.pwnedpasswords.com"));
        assertFalse(PwnedPasswords.isValidUrl("https://"));
        assertFalse(PwnedPasswords.isValidUrl("https://api.pwned passwords.com"));
        assertFalse(PwnedPasswords.isValidUrl("ftp://api.pwnedpasswords.com"));
        assertFalse(PwnedPasswords.isValidUrl("https://user:pass@api.pwnedpasswords.com"));
        assertFalse(PwnedPasswords.isValidUrl(null));
    }

    @Test
    void threshold_IsOneOccurrence() {
        assertEquals(1, PwnedPasswords.THRESHOLD);
    }

    @Test
    void resolveUrl_DefaultOffAndTrim() {
        assertEquals("https://api.pwnedpasswords.com", PwnedPasswords.resolveUrl(null));
        assertNull(PwnedPasswords.resolveUrl(""));
        assertNull(PwnedPasswords.resolveUrl("  "));
        assertNull(PwnedPasswords.resolveUrl("off"));
        assertNull(PwnedPasswords.resolveUrl("OFF"));
        assertEquals("http://pwned-stub:8191", PwnedPasswords.resolveUrl(" http://pwned-stub:8191/ "));
    }

    @Test
    void check_LeakedAndCleanPasswordsAreTold() {
        PwnedPasswords checker = checker();

        assertTrue(checker.check(LEAKED) == PwnedPasswords.Result.PWNED);
        assertFalse(checker.check("Test1234!") == PwnedPasswords.Result.PWNED);
    }
}
