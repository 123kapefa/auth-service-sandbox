package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.lang.reflect.Proxy;
import java.util.HashMap;
import java.util.Map;

import org.junit.jupiter.api.Test;
import org.keycloak.models.UserSessionModel;
import org.keycloak.sessions.AuthenticationSessionModel;

/**
 * 17.5: настройка второго фактора в обязательном действии 17.1 не даёт step-up подтверждения (mfa_at), а предъявление
 * существующего фактора — даёт. Иначе украденная сессия админа без фактора завела бы свой TOTP и получила mfa_at = сейчас.
 */
class AdminSecondFactorMarkTest {

    private final Map<String, String> authNotes = new HashMap<>();
    private final Map<String, String> sessionNotes = new HashMap<>();

    private AuthenticationSessionModel auth() {
        return (AuthenticationSessionModel) Proxy.newProxyInstance(getClass().getClassLoader(),
            new Class<?>[] {AuthenticationSessionModel.class}, (proxy, method, args) -> {
                if (method.getName().equals("setUserSessionNote")) {
                    authNotes.put((String) args[0], (String) args[1]);
                }
                return null;
            });
    }

    private UserSessionModel session() {
        return (UserSessionModel) Proxy.newProxyInstance(getClass().getClassLoader(),
            new Class<?>[] {UserSessionModel.class}, (proxy, method, args) -> {
                if (method.getName().equals("setNote")) {
                    sessionNotes.put((String) args[0], (String) args[1]);
                }
                return null;
            });
    }

    @Test
    void factorSetup_marksRequirementButNotStepUpTime() {
        AdminSecondFactorAction.markPassed(auth(), session(), false);

        assertEquals(AdminSecondFactorRules.SESSION_NOTE_VALUE, authNotes.get(AdminSecondFactorRules.SESSION_NOTE));
        assertEquals(AdminSecondFactorRules.SESSION_NOTE_VALUE, sessionNotes.get(AdminSecondFactorRules.SESSION_NOTE));
        assertFalse(authNotes.containsKey(SecondFactorAt.NOTE));
        assertFalse(sessionNotes.containsKey(SecondFactorAt.NOTE));
    }

    @Test
    void factorPresented_marksStepUpTimeToo() {
        AdminSecondFactorAction.markPassed(auth(), session(), true);

        assertTrue(Long.parseLong(authNotes.get(SecondFactorAt.NOTE)) > 0);
        assertTrue(Long.parseLong(sessionNotes.get(SecondFactorAt.NOTE)) > 0);
    }
}
