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
        List<String> all = List.of("profile.view", "users.roles.manage", "audit.view", "orders.view", "roles.manage", "users.credentials.manage", "sign-in.manage", "services.manage", "users.block", "users.phone.change", "invitations.manage");

        assertEquals(List.of("profile.view", "orders.view"), StaffOnlyRules.withoutAdminArea(all));
    }

    @Test
    void everyPrivilegedPermissionOfTheSecondFactorRuleIsCovered() {
        assertTrue(StaffOnlyRules.withoutAdminArea(AdminSecondFactorRules.PRIVILEGED_PERMISSIONS).isEmpty());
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
    void onlyASessionWithTheStaffUserOfTheLinkKeepsAdminArea() {
        assertTrue(StaffOnlyRules.viaStaff("staff.user-1", "user-1"));
        assertFalse(StaffOnlyRules.viaStaff(null, "user-1")); // сессия паролем: пользователя на стороне провайдера нет
        assertFalse(StaffOnlyRules.viaStaff("staff.user-1", null)); // аккаунт не привязан
        assertFalse(StaffOnlyRules.viaStaff("yandex.user-1", "user-1")); // сессия через другой провайдер
        assertFalse(StaffOnlyRules.viaStaff("staff.other", "user-1")); // сессия чужим рабочим аккаунтом
    }

    @Test
    void mainAdminRoleIsGrantedAndRevokedOnlyByTheMapperThatGrantedIt() {
        assertEquals(MainAdminRoleMapper.Action.GRANT, MainAdminRoleMapper.decide(true, false, false));
        assertEquals(MainAdminRoleMapper.Action.NONE, MainAdminRoleMapper.decide(true, true, false));
        assertEquals(MainAdminRoleMapper.Action.REVOKE, MainAdminRoleMapper.decide(false, true, true));
        // Обычный админ с ролью admin, вошедший через staff без отметки главного: роль остаётся.
        assertEquals(MainAdminRoleMapper.Action.NONE, MainAdminRoleMapper.decide(false, true, false));
        assertEquals(MainAdminRoleMapper.Action.NONE, MainAdminRoleMapper.decide(false, false, false));
    }
}
