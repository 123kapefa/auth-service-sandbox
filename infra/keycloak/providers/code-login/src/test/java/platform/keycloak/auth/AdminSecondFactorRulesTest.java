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

    // Вход через вход сотрудников (19.x): второй фактор там уже предъявлен, в проекте его не спрашиваем и второй раз не заводим.
    @Test
    void staffLoginWithFactor_satisfiesTheRequirement_forAnyCredentials() {
        String staff = ConsentChannel.external("staff");
        assertTrue(AdminSecondFactorRules.staffFactor(staff, "1797355000", null, true));
        for (boolean totp : new boolean[] {false, true}) {
            for (boolean key : new boolean[] {false, true}) {
                assertEquals(NONE, AdminSecondFactorRules.evaluate(true, false, true, totp, key, true, staff, false, true), "totp=" + totp + " key=" + key);
            }
        }
    }

    @Test
    void staffFactor_notAcceptedWhenLoginBrokerDoesNotMatchTheStaffLink() {
        String staff = ConsentChannel.external(StaffOnlyRules.STAFF_ALIAS);
        // Привязка staff к открытой сессии (idp_link) ставит заметку канала и отметки, но заметку брокера входа — нет (20.15).
        assertFalse(AdminSecondFactorRules.staffFactor(staff, "1797355000", null, false));
        assertFalse(AdminSecondFactorRules.staffFactor(staff, null, "true", false));
        assertTrue(AdminSecondFactorRules.staffFactor(staff, "1797355000", null, true));
        assertTrue(AdminSecondFactorRules.staffFactor(staff, null, "true", true));
    }

    @Test
    void staffFactor_needsStaffChannelAndPositiveTime() {
        String staff = ConsentChannel.external("staff");
        assertTrue(AdminSecondFactorRules.staffFactor(staff, " 1797355000 ", null, true));
        assertFalse(AdminSecondFactorRules.staffFactor(staff, null, null, true));
        assertFalse(AdminSecondFactorRules.staffFactor(staff, "", null, true));
        assertFalse(AdminSecondFactorRules.staffFactor(staff, "0", null, true));
        assertFalse(AdminSecondFactorRules.staffFactor(staff, "-5", null, true));
        assertFalse(AdminSecondFactorRules.staffFactor(staff, "abc", null, true));
        // другой провайдер, пароль, код и открытая сессия — не вход сотрудников, даже с чужой отметкой
        for (String channel : new String[] {ConsentChannel.external("yandex"), ConsentChannel.PASSWORD, ConsentChannel.PHONE_CODE,
                ConsentChannel.EMAIL_CODE, ConsentChannel.PASSKEY, ConsentChannel.SESSION}) {
            assertFalse(AdminSecondFactorRules.staffFactor(channel, "1797355000", "true", true), channel);
        }
    }

    @Test
    void staffLoginWithoutFactorMark_isTreatedLikeAnyExternalLogin() {
        String staff = ConsentChannel.external("staff");
        assertEquals(SETUP, AdminSecondFactorRules.evaluate(true, false, true, false, false, true, staff, false, AdminSecondFactorRules.staffFactor(staff, null, null, true)));
        assertEquals(SIGN_IN_WITH_KEY, AdminSecondFactorRules.evaluate(true, false, true, false, true, true, staff, false, AdminSecondFactorRules.staffFactor(staff, "0", null, true)));
    }

    @Test
    void passwordLoginOfTheSameAdmin_stillNeedsTheProjectFactor() {
        // защита от входа в обход входа сотрудников не ослаблена
        assertEquals(SETUP, eval(false, false, ConsentChannel.PASSWORD));
        assertEquals(SIGN_IN_WITH_KEY, eval(false, true, ConsentChannel.PASSWORD));
    }

    // Первый вход нового админа: приложение настраивается в входе сотрудников, mfa_at там ещё нет, но отметка «фактор есть» пришла.
    @Test
    void staffFactorNote_satisfiesWithoutMfaAt_onlyInStaffChannel() {
        String staff = ConsentChannel.external("staff");
        assertTrue(AdminSecondFactorRules.staffFactor(staff, null, "true", true));
        assertTrue(AdminSecondFactorRules.staffFactor(staff, "0", " true ", true));
        assertFalse(AdminSecondFactorRules.staffFactor(staff, null, "false", true));
        assertFalse(AdminSecondFactorRules.staffFactor(staff, null, "", true));
        assertFalse(AdminSecondFactorRules.staffFactor(staff, null, "yes", true));
        for (String channel : new String[] {ConsentChannel.external("yandex"), ConsentChannel.external("esia"), ConsentChannel.PASSWORD,
                ConsentChannel.PHONE_CODE, ConsentChannel.EMAIL_CODE, ConsentChannel.SESSION}) {
            assertFalse(AdminSecondFactorRules.staffFactor(channel, null, "true", true), channel);
        }
        assertEquals(NONE, AdminSecondFactorRules.evaluate(true, false, true, false, false, true, staff, false, AdminSecondFactorRules.staffFactor(staff, null, "true", true)));
    }

    @Test
    void secondFactorCredential_isAppOrKey_notPasswordOrCodes() {
        assertTrue(AdminSecondFactorRules.hasSecondFactorCredential(List.of("password", "otp")));
        assertTrue(AdminSecondFactorRules.hasSecondFactorCredential(List.of("webauthn-passwordless")));
        assertTrue(AdminSecondFactorRules.hasSecondFactorCredential(List.of("webauthn")));
        assertFalse(AdminSecondFactorRules.hasSecondFactorCredential(List.of("password")));
        assertFalse(AdminSecondFactorRules.hasSecondFactorCredential(List.of()));
        assertFalse(AdminSecondFactorRules.hasSecondFactorCredential(List.of("recovery-authn-codes")));
    }
}
