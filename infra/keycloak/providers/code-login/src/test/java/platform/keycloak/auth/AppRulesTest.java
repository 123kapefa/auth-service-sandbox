package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;
import static org.junit.jupiter.api.Assumptions.assumeTrue;

import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;
import org.keycloak.util.JsonSerialization;

/** Правила создания приложения из админки (ADR 0036): код, название, роль, адреса возврата, область токена. */
class AppRulesTest {

    @ParameterizedTest
    @ValueSource(strings = {"orders", "manager-1c", "ab", "a1", "shop-2"})
    void goodCodes(String code) {
        assertTrue(AppRules.code(code).ok(), code);
    }

    @ParameterizedTest
    @ValueSource(strings = {"", "a", "1orders", "-orders", "orders-", "Orders", "orders_x", "заказы", "orders web", "a--", "orders/../x"})
    void badCodes(String code) {
        assertFalse(AppRules.code(code).ok(), code);
    }

    @Test
    void codeLengthIsAtMostForty() {
        assertTrue(AppRules.code("a" + "b".repeat(38) + "c").ok()); // 40
        assertFalse(AppRules.code("a" + "b".repeat(39) + "c").ok()); // 41
        assertFalse(AppRules.code(null).ok());
    }

    @ParameterizedTest
    @ValueSource(strings = {"auth-api", "auth-bff", "account", "account-console", "admin-cli", "broker", "realm-management",
        "security-admin-console", "admin-permissions", "orders-web", "orders-contract", "service-account-x"})
    void reservedCodes(String code) {
        assertFalse(AppRules.code(code).ok(), code);
    }

    @Test
    void nameIsTrimmedAndBounded() {
        assertEquals("Заказы", AppRules.name("  Заказы ").value());
        assertFalse(AppRules.name("   ").ok());
        assertFalse(AppRules.name(null).ok());
        assertFalse(AppRules.name("a".repeat(101)).ok());
        assertTrue(AppRules.name("a".repeat(100)).ok());
        assertFalse(AppRules.name("a\u0007b").ok());
    }

    @Test
    void defaultRoleIsOptional() {
        assertTrue(AppRules.defaultRole(null).ok());
        assertEquals(null, AppRules.defaultRole("  ").value());
        assertEquals("customer", AppRules.defaultRole(" customer ").value());
        assertFalse(AppRules.defaultRole("Customer").ok());
        assertFalse(AppRules.defaultRole("access-denied").ok());
        assertFalse(AppRules.defaultRole("x").ok());
    }

    @Test
    void urlsBecomeNormalizedOrigins() {
        AppRules.Checked<List<String>> result = AppRules.webUrls(List.of(
            "https://App.Example.com", "https://app.example.com/", "http://localhost:5300", " http://127.0.0.1:3000/ ", "https://app.example.com:8443"));

        assertTrue(result.ok(), result.message());
        assertEquals(List.of("https://app.example.com", "http://localhost:5300", "http://127.0.0.1:3000", "https://app.example.com:8443"), result.value());
    }

    @Test
    void noUrlsIsFine() {
        assertEquals(List.of(), AppRules.webUrls(null).value());
        assertEquals(List.of(), AppRules.webUrls(List.of()).value());
    }

    @ParameterizedTest
    @ValueSource(strings = {
        "http://app.example.com", "ftp://app.example.com", "javascript:alert(1)", "https://*.example.com", "https://app.example.com/*",
        "https://app.example.com/path", "https://app.example.com?x=1", "https://app.example.com#f", "https://user:pw@app.example.com",
        "https://", "app.example.com", "https://app example.com", "https://app.example.com:0", "https://app.example.com:70000", "//app.example.com", "",
        "http://localhost.evil.com", "https://app.example.com/%2e%2e"})
    void dangerousOrBrokenUrlsAreRejected(String url) {
        assertFalse(AppRules.webUrls(List.of(url)).ok(), url);
    }

    @Test
    void httpIsOnlyForLocalhost_withAClearMessage() {
        AppRules.Checked<List<String>> result = AppRules.webUrls(List.of("http://app.example.com"));

        assertFalse(result.ok());
        assertEquals("webUrls", result.field());
        assertTrue(result.message().contains("localhost"));
    }

    @Test
    void atMostFiveUrls() {
        List<String> six = new ArrayList<>();
        for (int i = 0; i < 6; i++) {
            six.add("https://a" + i + ".example.com");
        }
        assertFalse(AppRules.webUrls(six).ok());
        assertTrue(AppRules.webUrls(six.subList(0, 5)).ok());
    }

    @Test
    void duplicatesCollapse() {
        assertEquals(List.of("https://a.example.com"), AppRules.webUrls(List.of("https://a.example.com", "https://A.example.com/")).value());
    }

    @Test
    void contractMappers_matchTheSandboxRealmTemplate() throws Exception {
        // Область токена «Менеджера 1С» в realm песочницы — образец для add-app.py; плагин обязан делать то же.
        Path realm = Path.of("../../realm/sandbox-realm.json");
        // При сборке образа Keycloak в контексте Docker лежит только папка плагина: сверка идёт там, где realm рядом (CI плагина, локальный прогон).
        assumeTrue(Files.exists(realm), "realm песочницы недоступен");
        Map<?, ?> json = JsonSerialization.readValue(Files.readString(realm), Map.class);
        List<?> scopes = (List<?>) json.get("clientScopes");
        Map<?, ?> scope = scopes.stream().map(s -> (Map<?, ?>) s).filter(s -> "manager-1c-contract".equals(s.get("name"))).findFirst().orElseThrow();
        List<AppRules.MapperSpec> expected = new ArrayList<>();
        for (Object mapper : (List<?>) scope.get("protocolMappers")) {
            Map<?, ?> m = (Map<?, ?>) mapper;
            @SuppressWarnings("unchecked")
            Map<String, String> config = (Map<String, String>) m.get("config");
            expected.add(new AppRules.MapperSpec((String) m.get("name"), (String) m.get("protocolMapper"), config));
        }

        assertEquals(expected, AppRules.contractMappers("manager-1c"));
    }

    @Test
    void namesOfDerivedObjects() {
        assertEquals("orders-contract", AppRules.contractScope("orders"));
        assertEquals("orders-web", AppRules.webClient("orders"));
        assertTrue(AppRules.contractDescription("Заказы").contains("«Заказы»"));
    }

    @Test
    void nameRejectsInvisibleDirectionMarks() {
        assertFalse(AppRules.name("Заказы\u202Egnp").ok());
        assertTrue(AppRules.name("Заказы").ok());
    }

    @Test
    void defaultPortIsDropped() {
        assertEquals(List.of("https://app.example.com", "http://localhost:3000"),
            AppRules.webUrls(List.of("https://app.example.com:443", "http://localhost:3000")).value());
        assertEquals(List.of("http://localhost"), AppRules.webUrls(List.of("http://localhost:80")).value());
    }

    @Test
    void nonAsciiHostAsksForPunycode() {
        AppRules.Checked<List<String>> checked = AppRules.webUrls(List.of("https://пример.рф"));
        assertFalse(checked.ok());
        assertTrue(checked.message().contains("punycode"));
    }

    @Test
    void codeWithTrailingNewlineIsRejected() {
        assertFalse(AppRules.code("orders\n").ok());
    }
}
