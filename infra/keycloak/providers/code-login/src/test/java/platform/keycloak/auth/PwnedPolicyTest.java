package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import org.junit.jupiter.api.Test;

/** Политика паролей realm как строка: включить и выключить проверку, не трогая остальные правила. */
class PwnedPolicyTest {

    @Test
    void isOn_FindsThePolicy() {
        assertTrue(PwnedPolicy.isOn("length(8) and platformPwned(on)"));
        assertTrue(PwnedPolicy.isOn("platformPwned(on)"));
        assertFalse(PwnedPolicy.isOn("length(8) and notUsername"));
        assertFalse(PwnedPolicy.isOn(""));
        assertFalse(PwnedPolicy.isOn(null));
    }

    @Test
    void with_Enable_AddsAtTheEnd_AndKeepsOthers() {
        assertEquals("length(8) and maxLength(128) and notUsername and platformPwned(on)",
            PwnedPolicy.with("length(8) and maxLength(128) and notUsername", true));
        assertEquals("platformPwned(on)", PwnedPolicy.with("", true));
        assertEquals("platformPwned(on)", PwnedPolicy.with(null, true));
    }

    @Test
    void with_Enable_Twice_NoDuplicate() {
        assertEquals("length(8) and platformPwned(on)", PwnedPolicy.with("length(8) and platformPwned(on)", true));
    }

    @Test
    void with_Disable_RemovesOnlyIt() {
        assertEquals("length(8) and notUsername", PwnedPolicy.with("length(8) and platformPwned(on) and notUsername", false));
        assertEquals("", PwnedPolicy.with("platformPwned(on)", false));
        assertEquals("length(8)", PwnedPolicy.with("length(8)", false));
    }
}
