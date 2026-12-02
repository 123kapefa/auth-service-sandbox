package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;

class AdminSecondFactorRulesTest {

    private static final String[] CHANNELS = {
        ConsentChannel.PASSWORD, ConsentChannel.PHONE_CODE, ConsentChannel.EMAIL_CODE, ConsentChannel.PASSKEY,
        ConsentChannel.SESSION, ConsentChannel.external("yandex")};

    @Test
    void privilegedList_isManageRolesAndManageRoles() {
        assertEquals(List.of("users.roles.manage", "roles.manage"), AdminSecondFactorRules.PRIVILEGED_PERMISSIONS);
    }

    @Test
    void settingDefaultsToOff() {
        assertFalse(AdminSecondFactorRules.enabled(Map.<String, String>of()::get));
        assertFalse(AdminSecondFactorRules.enabled(Map.of(AdminSecondFactorRules.ENABLED, "false")::get));
        assertFalse(AdminSecondFactorRules.enabled(Map.of(AdminSecondFactorRules.ENABLED, "")::get));
        assertTrue(AdminSecondFactorRules.enabled(Map.of(AdminSecondFactorRules.ENABLED, "true")::get));
    }

    @Test
    void settingOffOrNotPrivileged_neverRequired() {
        for (String channel : CHANNELS) {
            assertFalse(AdminSecondFactorRules.needsSetup(false, true, false, false, channel), channel);
            assertFalse(AdminSecondFactorRules.needsSetup(true, false, false, false, channel), channel);
        }
    }

    @Test
    void privilegedWithoutFactor_setupAtAnyLogin_codeLoginIsNotAFactor() {
        for (String channel : CHANNELS) {
            assertTrue(AdminSecondFactorRules.needsSetup(true, true, false, false, channel), channel);
        }
    }

    @Test
    void privilegedWithTotp_nothingToSetup() {
        for (String channel : CHANNELS) {
            assertFalse(AdminSecondFactorRules.needsSetup(true, true, true, false, channel), channel);
            assertFalse(AdminSecondFactorRules.needsSetup(true, true, true, true, channel), channel);
        }
    }

    @Test
    void privilegedWithPasskeyOnly_countsOnlyWhenSignedInWithIt() {
        assertFalse(AdminSecondFactorRules.needsSetup(true, true, false, true, ConsentChannel.PASSKEY));
        assertFalse(AdminSecondFactorRules.needsSetup(true, true, false, true, ConsentChannel.SESSION));
        assertTrue(AdminSecondFactorRules.needsSetup(true, true, false, true, ConsentChannel.PASSWORD));
        assertTrue(AdminSecondFactorRules.needsSetup(true, true, false, true, ConsentChannel.PHONE_CODE));
        assertTrue(AdminSecondFactorRules.needsSetup(true, true, false, true, ConsentChannel.EMAIL_CODE));
        assertTrue(AdminSecondFactorRules.needsSetup(true, true, false, true, ConsentChannel.external("esia")));
    }
}
