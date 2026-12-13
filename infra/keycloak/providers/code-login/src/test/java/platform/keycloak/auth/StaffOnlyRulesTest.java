package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;

class StaffOnlyRulesTest {

    @Test
    void managementPermissionsAreRemoved_otherPermissionsStayInOrder() {
        List<String> all = List.of("profile.view", "users.roles.manage", "audit.view", "roles.manage", "users.credentials.manage", "sign-in.manage", "services.manage", "users.block");

        assertEquals(List.of("profile.view", "audit.view", "users.block"), StaffOnlyRules.withoutManagement(all));
    }

    @Test
    void everyPrivilegedPermissionOfTheSecondFactorRuleIsCovered() {
        assertTrue(StaffOnlyRules.withoutManagement(AdminSecondFactorRules.PRIVILEGED_PERMISSIONS).isEmpty());
    }

    @Test
    void enabledOnlyByExactTrue() {
        assertTrue(StaffOnlyRules.enabled(Map.of(StaffOnlyRules.ATTRIBUTE, "true")::get));
        assertFalse(StaffOnlyRules.enabled(Map.of(StaffOnlyRules.ATTRIBUTE, "false")::get));
        assertFalse(StaffOnlyRules.enabled(Map.<String, String>of()::get));
    }

    @Test
    void signUpByCode_isAllowedUnlessRealmSaysFalse() {
        assertTrue(ProjectSignInRealm.signUpByCode(Map.<String, String>of()::get));
        assertTrue(ProjectSignInRealm.signUpByCode(Map.of(ProjectSignInRealm.SIGN_UP_BY_CODE, "true")::get));
        assertFalse(ProjectSignInRealm.signUpByCode(Map.of(ProjectSignInRealm.SIGN_UP_BY_CODE, "false")::get));
    }

    @Test
    void onlyTheStaffProviderSessionKeepsManagement() {
        assertTrue(StaffOnlyRules.viaStaff("staff"));
        assertFalse(StaffOnlyRules.viaStaff(null));
        assertFalse(StaffOnlyRules.viaStaff("yandex"));
        assertFalse(StaffOnlyRules.viaStaff("Staff"));
    }
}
