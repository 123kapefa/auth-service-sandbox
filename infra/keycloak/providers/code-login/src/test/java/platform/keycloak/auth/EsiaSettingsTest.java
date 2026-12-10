package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.HashMap;
import java.util.Map;

import org.junit.jupiter.api.Test;

class EsiaSettingsTest {

    private static Map<String, String> config(String id, String url, String hash, String env) {
        Map<String, String> config = new HashMap<>();
        config.put("clientId", id);
        config.put("signerUrl", url);
        config.put("certificateHash", hash);
        config.put("platform.esiaEnvironment", env);
        return config;
    }

    @Test
    void fingerprintChangesWithAnyCheckedValue() {
        Map<String, String> base = config("SYS", "https://signer.example.com/sign", "AB".repeat(32), "test");
        String fingerprint = EsiaSettings.fingerprint(base);

        assertEquals(fingerprint, EsiaSettings.fingerprint(new HashMap<>(base)));
        for (String key : new String[] {"clientId", "signerUrl", "certificateHash", "platform.esiaEnvironment"}) {
            Map<String, String> changed = new HashMap<>(base);
            changed.put(key, changed.get(key) + "x");
            assertNotEquals(fingerprint, EsiaSettings.fingerprint(changed), key);
        }
    }

    @Test
    void fingerprintDoesNotDependOnTheTokenOrTheCheckResult() {
        Map<String, String> base = config("SYS", "https://signer.example.com/sign", "AB".repeat(32), "prod");
        Map<String, String> other = new HashMap<>(base);
        other.put("clientSecret", "token-token-token-1");
        other.put("platform.esiaCheckedAt", "2026-12-10T00:00:00Z");

        assertEquals(EsiaSettings.fingerprint(base), EsiaSettings.fingerprint(other));
    }

    @Test
    void fingerprintIsNotAmbiguousAcrossFields() {
        assertNotEquals(EsiaSettings.fingerprint(config("AB", "C", "D", "test")), EsiaSettings.fingerprint(config("A", "BC", "D", "test")));
    }

    @Test
    void tokenMovesWithTheHostOnly() {
        assertFalse(EsiaSettings.tokenWouldMoveToAnotherHost("https://signer.corp/sign", "https://signer.corp/other"));
        assertFalse(EsiaSettings.tokenWouldMoveToAnotherHost("https://Signer.Corp./sign", "https://signer.corp/sign"));
        assertTrue(EsiaSettings.tokenWouldMoveToAnotherHost("https://signer.corp/sign", "https://evil.example.com/sign"));
        assertFalse(EsiaSettings.tokenWouldMoveToAnotherHost(null, "https://signer.corp/sign"));
        assertFalse(EsiaSettings.tokenWouldMoveToAnotherHost("https://signer.corp/sign", null));
    }
}
