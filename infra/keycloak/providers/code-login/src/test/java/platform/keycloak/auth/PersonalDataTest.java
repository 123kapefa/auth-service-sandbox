package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;

import org.junit.jupiter.api.Test;

class PersonalDataTest {

    @Test
    void phoneKeepsOnlyLastFourDigits() {
        assertEquals("+7••••••3456", PersonalData.maskPhone("79991233456"));
        assertEquals("+7••••••3456", PersonalData.maskPhone("+7 (999) 123-34-56"));
        assertEquals("+••••••5678", PersonalData.maskPhone("+49 30 12345678"));
    }

    @Test
    void shortOrEmptyPhoneIsFullyMasked() {
        assertEquals("••••••", PersonalData.maskPhone("12345"));
        // 8–9 цифр — только две последние (четыре были бы половиной номера)
        assertEquals("+••••••78", PersonalData.maskPhone("12345678"));
        assertEquals("+••••••89", PersonalData.maskPhone("123456789"));
        assertEquals("••••••", PersonalData.maskPhone("abc"));
        assertEquals("", PersonalData.maskPhone(null));
    }

    @Test
    void emailKeepsFirstLetterAndDomain() {
        assertEquals("i•••@example.com", PersonalData.maskEmail("ivan.petrov@example.com"));
        assertEquals("••••••", PersonalData.maskEmail("no-at-sign"));
        assertEquals("••••••", PersonalData.maskEmail("@example.com"));
        assertEquals("", PersonalData.maskEmail(null));
    }

    @Test
    void loginIsMaskedAsPhoneOrEmailOtherwiseFully() {
        assertEquals("+7••••••3456", PersonalData.maskLogin("79991233456"));
        assertEquals("i•••@example.com", PersonalData.maskLogin("ivan@example.com"));
        assertEquals("••••••", PersonalData.maskLogin("admin"));
        assertEquals("", PersonalData.maskLogin(null));
    }

    @Test
    void maskedValueNeverContainsTheOriginal() {
        assertFalse(PersonalData.maskPhone("79991233456").contains("999123"));
        assertFalse(PersonalData.maskEmail("ivan@example.com").contains("ivan"));
    }

    @Test
    void errorTypeHasNoMessage() {
        assertEquals("IllegalStateException", PersonalData.errorType(new IllegalStateException("a@b.ru")));
    }
}
