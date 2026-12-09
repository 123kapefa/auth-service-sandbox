package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;

class ExternalLoginRulesTest {

    @ParameterizedTest
    @ValueSource(strings = {"abc123", "my-app_1.0", "A1b2C3d4e5f6a7b8c9d0e1f2a3b4c5d6"})
    void goodClientIds(String value) {
        assertTrue(ExternalLoginRules.clientId(value).ok());
    }

    @ParameterizedTest
    @ValueSource(strings = {"", "  ", "with space", "кириллица", "a/b", "a;b", "a\nb", "<script>"})
    void badClientIds(String value) {
        assertFalse(ExternalLoginRules.clientId(value).ok());
    }

    @Test
    void clientIdIsTrimmedAndBounded() {
        assertEquals("abc", ExternalLoginRules.clientId("  abc ").value());
        assertTrue(ExternalLoginRules.clientId("a".repeat(100)).ok());
        assertFalse(ExternalLoginRules.clientId("a".repeat(101)).ok());
        assertFalse(ExternalLoginRules.clientId(null).ok());
    }

    @ParameterizedTest
    @ValueSource(strings = {"1234567890123456", "a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6", "p@ss-w0rd!#$%^&*()ab"})
    void goodSecrets(String value) {
        assertTrue(ExternalLoginRules.clientSecret(value).ok());
    }

    @ParameterizedTest
    @ValueSource(strings = {"", "short", "12345678", "has space inside!!", " leading123456789", "trailing123456789 ", "line\nbreak1234567", "tab\there12345678", "кириллица12345678"})
    void badSecrets(String value) {
        assertFalse(ExternalLoginRules.clientSecret(value).ok());
    }

    @Test
    void secretIsNeverTrimmedOrChanged() {
        assertFalse(ExternalLoginRules.clientSecret("abcdefghabcdefgh\n").ok());
        assertEquals("abcdefghabcdefgh", ExternalLoginRules.clientSecret("abcdefghabcdefgh").value());
    }

    @Test
    void secretLengthIsBounded() {
        assertTrue(ExternalLoginRules.clientSecret("a".repeat(200)).ok());
        assertFalse(ExternalLoginRules.clientSecret("a".repeat(201)).ok());
        assertFalse(ExternalLoginRules.clientSecret(null).ok());
    }

    @Test
    void errorsNameTheField() {
        assertEquals("clientId", ExternalLoginRules.clientId("!").field());
        assertEquals("clientSecret", ExternalLoginRules.clientSecret("x").field());
    }

    @Test
    void secretErrorNeverEchoesTheSecret() {
        String secret = "bad secret value";
        assertFalse(ExternalLoginRules.clientSecret(secret).message().contains(secret));
    }

    @Test
    void blankFieldMeansUnchanged() {
        assertNull(ExternalLoginRules.blankToNull(null));
        assertNull(ExternalLoginRules.blankToNull(""));
        assertNull(ExternalLoginRules.blankToNull("   "));
        assertEquals("abc", ExternalLoginRules.blankToNull("abc"));
    }

    @ParameterizedTest
    @ValueSource(strings = {"${vault.key}1234567", "abcdefgh${x}defghij", "1234567890123456${"})
    void vaultReferencesAreRejectedInSecrets(String value) {
        assertFalse(ExternalLoginRules.clientSecret(value).ok());
    }

    @Test
    void dollarWithoutBraceIsFine() {
        assertTrue(ExternalLoginRules.clientSecret("pa$$word12345678").ok());
    }

    @Test
    void staleHintIsNotShown() {
        assertEquals("x7y8", ExternalLoginRules.currentHint("a1b2c3d4e5f6x7y8", "x7y8"));
        assertNull(ExternalLoginRules.currentHint("a1b2c3d4e5f6zzzz", "x7y8"), "секрет сменили снаружи");
        assertNull(ExternalLoginRules.currentHint(null, "x7y8"));
        assertNull(ExternalLoginRules.currentHint("a1b2c3d4e5f6x7y8", null));
        assertNull(ExternalLoginRules.currentHint("a1b2c3d4e5f6x7y8", "y8"), "подсказка не той длины");
    }

    @Test
    void hintIsTheLastFourAndNeverMoreThanAQuarter() {
        assertEquals("x7y8", ExternalLoginRules.secretHint("a1b2c3d4e5f6x7y8"));
        assertEquals("3456", ExternalLoginRules.secretHint("1234567890123456"));
        assertNull(ExternalLoginRules.secretHint(null));
        assertNull(ExternalLoginRules.secretHint("short"));
        assertNull(ExternalLoginRules.secretHint("12345678"));
    }
}
