package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.Map;

import org.junit.jupiter.api.Test;
import org.keycloak.Config;

/** Настройка api-url: не задан — настоящий сервис; off и пусто — выключено тихо; не адрес («false», «none», опечатка) — выключено, а в лог ERROR. */
class PwnedPasswordPolicyProviderFactoryTest {

    private static Config.Scope scope(String apiUrl) {
        Map<String, String> values = apiUrl == null ? Map.of() : Map.of("api-url", apiUrl);
        return new Config.SystemPropertiesScope("test.") {
            @Override
            public String get(String key) {
                return values.get(key);
            }

            @Override
            public String get(String key, String defaultValue) {
                return values.getOrDefault(key, defaultValue);
            }
        };
    }

    private static PwnedPasswordPolicyProviderFactory init(String apiUrl) {
        PwnedPasswordPolicyProviderFactory factory = new PwnedPasswordPolicyProviderFactory();
        factory.init(scope(apiUrl));
        return factory;
    }

    @Test
    void notSet_DefaultService_Available() {
        assertTrue(init(null).isAvailable());
    }

    @Test
    void validUrl_Available() {
        assertTrue(init("http://pwned-stub:8191").isAvailable());
        assertTrue(init("https://api.pwnedpasswords.com/").isAvailable());
    }

    @Test
    void offAndEmpty_QuietlyDisabled() {
        assertFalse(init("off").isAvailable());
        assertFalse(init("OFF").isAvailable());
        assertFalse(init("").isAvailable());
    }

    @Test
    void notAnAddress_Disabled() {
        assertFalse(init("false").isAvailable());
        assertFalse(init("none").isAvailable());
        assertFalse(init("htps://api.pwnedpasswords.com").isAvailable());
        assertFalse(init("api.pwnedpasswords.com").isAvailable());
        assertFalse(init("ftp://api.pwnedpasswords.com").isAvailable());
    }
}
