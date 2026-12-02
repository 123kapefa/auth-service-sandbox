package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;
import org.junit.jupiter.params.provider.ValueSource;

class PhoneNormalizerTest {

    @ParameterizedTest(name = "«{0}» → {1}")
    @CsvSource(delimiter = '|', value = {
        "79990000001          | 79990000001",
        "+79990000001         | 79990000001",
        "+7 (999) 000-00-01   | 79990000001",
        "8 999 000 00 01      | 79990000001",   // 8XXX → 7XXX
        "9990000001           | 79990000001",   // 10 цифр → 7 + номер
        "(999) 000-00-01      | 79990000001",
        "+44 20 7946 0958     | 442079460958",  // иностранный — цифры как есть
        // Контракт с сервисом (PhoneNumbersTests в tests/AuthService.UnitTests): эти случаи совпадают по строкам, менять — в обоих тестах сразу.
        "88002000600          | 78002000600",
        "1234567890           | 71234567890",
        "81312345678          | 71312345678",   // 11 цифр на «8» → «7…» даже у иностранного: сервис делает так же
        "442079460958         | 442079460958",
        "+8 800 200 06 00     | 78002000600",
    })
    void phones_areNormalizedToLogin(String input, String expected) {
        assertEquals(expected, PhoneNormalizer.toLogin(input).orElseThrow());
    }

    @ParameterizedTest(name = "«{0}» — не номер")
    @ValueSource(strings = {"customer@sandbox.test", "", "   ", "+7 999", "12345", "abc123", "7999000000112345678"})
    void notPhones_areRejected(String input) {
        assertTrue(PhoneNormalizer.toLogin(input).isEmpty());
    }

    @Test
    void null_isNotPhone() {
        assertTrue(PhoneNormalizer.toLogin(null).isEmpty());
    }

    @ParameterizedTest(name = "поле «{0}» → логин {1}")
    @CsvSource(delimiter = '|', value = {
        "8 (999) 000-00-01          | 79990000001",
        "1234567890                 | 71234567890",
        "'  customer@sandbox.test ' | customer@sandbox.test",
        "12345                      | 12345",   // не номер — ищем как есть
    })
    void normalizeLogin_phonesToDigits_restTrimmed(String input, String expected) {
        assertEquals(expected, PhoneNormalizer.normalizeLogin(input));
    }

    @Test
    void e164_addsPlus() {
        assertEquals("+79990000001", PhoneNormalizer.toE164("79990000001"));
    }
}
