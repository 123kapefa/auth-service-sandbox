package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;

import java.util.HashMap;
import java.util.Map;

import org.junit.jupiter.api.Test;

/** Уровни подтверждения и время второго фактора (17.5): чистая логика, без Keycloak. */
class StepUpTest {

    @Test
    void effectiveLevelIsTheStricterOfCodeAndAdmin() {
        assertEquals("none", StepUpRules.effective(null, null));
        assertEquals("recent", StepUpRules.effective("recent", null));
        assertEquals("recent", StepUpRules.effective(null, "recent"));
        assertEquals("second-factor", StepUpRules.effective("recent", "second-factor"));
        assertEquals("second-factor", StepUpRules.effective("second-factor", "recent"));
        assertEquals("second-factor", StepUpRules.effective("second-factor", "none"));
    }

    @Test
    void unknownLevelIsNoneAndDoesNotBreakTheToken() {
        assertEquals("none", StepUpRules.normalize("paranoid"));
        assertEquals("none", StepUpRules.normalize(""));
        assertEquals("recent", StepUpRules.effective("paranoid", "RECENT"));
    }

    @Test
    void secondFactorTimeComesFromFactorStepsOnly() {
        Map<String, Integer> completed = new HashMap<>();
        completed.put("exec-password", 2000);
        completed.put("exec-otp", 1000);
        Map<String, String> authenticators = Map.of("exec-password", "platform-password-login", "exec-otp", "auth-otp-form");
        // Шаг пароля новее, но фактором не считается.
        assertEquals(1000, SecondFactorAt.lastAt(null, completed, authenticators::get));
    }

    @Test
    void passkeyNoteAndOtpStepCombineToTheLatest() {
        Map<String, Integer> completed = Map.of("exec-otp", 1000);
        Map<String, String> authenticators = Map.of("exec-otp", "auth-otp-form");
        assertEquals(1500, SecondFactorAt.lastAt("1500", completed, authenticators::get));
        assertEquals(1000, SecondFactorAt.lastAt("500", completed, authenticators::get));
    }

    @Test
    void passwordLoginResetsPasskeyNote() {
        // Вход паролем пишет 0: время прошлого входа ключом новому входу не засчитывается.
        assertEquals(0, SecondFactorAt.lastAt("0", Map.of(), id -> null));
    }

    @Test
    void garbageIsNoFactor() {
        assertEquals(0, SecondFactorAt.lastAt("не число", Map.of("x", 5), id -> null));
        assertEquals(0, SecondFactorAt.lastAt(null, Map.of(), id -> null));
        assertEquals(0, SecondFactorAt.lastAt("-7", Map.of(), id -> null));
    }

    @Test
    void recoveryCodeAndWebauthnStepsCount() {
        Map<String, Integer> completed = Map.of("a", 10, "b", 20, "c", 30);
        Map<String, String> authenticators = Map.of(
            "a", "auth-recovery-authn-code-form", "b", "webauthn-authenticator", "c", "webauthn-authenticator-passwordless");
        assertEquals(30, SecondFactorAt.lastAt(null, completed, authenticators::get));
    }

    @Test
    void staffLoginNoteCountsAsSecondFactor() {
        assertEquals(1700, SecondFactorAt.lastAt(null, "1700", Map.of(), x -> null));
        assertEquals(1700, SecondFactorAt.lastAt("0", "1700", Map.of(), x -> null));
        assertEquals(0, SecondFactorAt.lastAt(null, "не число", Map.of(), x -> null));
        assertEquals(0, SecondFactorAt.lastAt(null, null, Map.of(), x -> null));
    }
}
