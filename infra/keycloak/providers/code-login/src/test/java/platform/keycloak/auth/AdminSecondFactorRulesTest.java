package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;
import static platform.keycloak.auth.AdminSecondFactorRules.Requirement.NONE;
import static platform.keycloak.auth.AdminSecondFactorRules.Requirement.SETUP;
import static platform.keycloak.auth.AdminSecondFactorRules.Requirement.SIGN_IN_AGAIN;
import static platform.keycloak.auth.AdminSecondFactorRules.Requirement.SIGN_IN_WITH_KEY;

import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;

import platform.keycloak.auth.AdminSecondFactorRules.Requirement;

class AdminSecondFactorRulesTest {

    /** Каналы НОВОГО входа (не открытая сессия). */
    private static final String[] LOGINS = {
        ConsentChannel.PASSWORD, ConsentChannel.PHONE_CODE, ConsentChannel.EMAIL_CODE, ConsentChannel.external("yandex"),
        ConsentChannel.external("esia")};
    private static final String[] NOT_KEY_LOGINS = LOGINS;

    // Привилегированный человек, требование включено, ключи в проекте работают.
    private static Requirement eval(boolean totp, boolean key, String channel) {
        return AdminSecondFactorRules.evaluate(true, false, true, totp, key, true, channel, false);
    }

    @Test
    void privilegedList_isExactlyTheFivePermissions() {
        assertEquals(
            List.of("users.roles.manage", "roles.manage", "users.credentials.manage", "sign-in.manage", "services.manage"),
            AdminSecondFactorRules.PRIVILEGED_PERMISSIONS);
    }

    @Test
    void settingDefaultsToOff() {
        assertFalse(AdminSecondFactorRules.enabled(Map.<String, String>of()::get));
        assertFalse(AdminSecondFactorRules.enabled(Map.of(AdminSecondFactorRules.ENABLED, "false")::get));
        assertFalse(AdminSecondFactorRules.enabled(Map.of(AdminSecondFactorRules.ENABLED, "")::get));
        assertTrue(AdminSecondFactorRules.enabled(Map.of(AdminSecondFactorRules.ENABLED, "true")::get));
    }

    @Test
    void settingOffOrNotPrivilegedOrServiceAccount_neverRequired() {
        String[] all = {ConsentChannel.PASSWORD, ConsentChannel.PASSKEY, ConsentChannel.SESSION, ConsentChannel.PHONE_CODE};
        for (String channel : all) {
            for (boolean totp : new boolean[] {false, true}) {
                for (boolean key : new boolean[] {false, true}) {
                    assertEquals(NONE, AdminSecondFactorRules.evaluate(false, false, true, totp, key, true, channel, false), "выключено " + channel);
                    assertEquals(NONE, AdminSecondFactorRules.evaluate(true, false, false, totp, key, true, channel, false), "не привилегирован " + channel);
                    assertEquals(NONE, AdminSecondFactorRules.evaluate(true, true, true, totp, key, true, channel, false), "служебная учётка " + channel);
                }
            }
        }
    }

    @Test
    void noFactorAtAll_setupAtAnyNewLogin_codeLoginIsNotAFactor() {
        for (String channel : LOGINS) {
            assertEquals(SETUP, eval(false, false, channel), channel);
        }
        assertEquals(SETUP, eval(false, false, ConsentChannel.SESSION)); // сессия без фактора и без заметки — первичная настройка
    }

    @Test
    void withTotp_nothingToSetup_stepOfTheFlowAsksTheCode() {
        for (String channel : LOGINS) {
            assertEquals(NONE, eval(true, false, channel), channel);
            assertEquals(NONE, eval(true, true, channel), channel);
        }
        assertEquals(NONE, eval(true, false, ConsentChannel.PASSKEY));
    }

    @Test
    void passkeyOnly_signedInWithAnotherWay_noNewFactorMayBeRegistered() {
        for (String channel : NOT_KEY_LOGINS) {
            assertEquals(SIGN_IN_WITH_KEY, eval(false, true, channel), channel); // не SETUP: нового фактора заводить нельзя
        }
    }

    @Test
    void passkeyOnly_signedInWithPasskey_done() {
        assertEquals(NONE, eval(false, true, ConsentChannel.PASSKEY));
    }

    @Test
    void passkeyOnly_ssoSession_isNotAFactor_untilNoteIsSet() {
        assertEquals(SIGN_IN_WITH_KEY, eval(false, true, ConsentChannel.SESSION));
        assertEquals(NONE, AdminSecondFactorRules.evaluate(true, false, true, false, true, true, ConsentChannel.SESSION, true));
    }

    @Test
    void totp_ssoSession_needsNote_otherwiseSignInAgain() {
        assertEquals(SIGN_IN_AGAIN, eval(true, false, ConsentChannel.SESSION));
        assertEquals(SIGN_IN_AGAIN, eval(true, true, ConsentChannel.SESSION));
        assertEquals(NONE, AdminSecondFactorRules.evaluate(true, false, true, true, false, true, ConsentChannel.SESSION, true));
    }

    @Test
    void passkeysDisabledInRealm_keyDoesNotCount() {
        for (String channel : LOGINS) {
            assertEquals(SETUP, AdminSecondFactorRules.evaluate(true, false, true, false, true, false, channel, false), channel);
        }
        assertEquals(SETUP, AdminSecondFactorRules.evaluate(true, false, true, false, true, false, ConsentChannel.SESSION, false));
        // приложение есть — как обычно
        assertEquals(NONE, AdminSecondFactorRules.evaluate(true, false, true, true, true, false, ConsentChannel.PASSWORD, false));
    }

    @Test
    void factorPresented_keyOrTotpOutsideSession() {
        assertTrue(AdminSecondFactorRules.factorPresented(false, ConsentChannel.PASSKEY));
        assertTrue(AdminSecondFactorRules.factorPresented(true, ConsentChannel.PASSWORD));
        assertTrue(AdminSecondFactorRules.factorPresented(true, ConsentChannel.external("yandex")));
        assertFalse(AdminSecondFactorRules.factorPresented(false, ConsentChannel.PASSWORD));
        assertFalse(AdminSecondFactorRules.factorPresented(true, ConsentChannel.SESSION));
    }
}
