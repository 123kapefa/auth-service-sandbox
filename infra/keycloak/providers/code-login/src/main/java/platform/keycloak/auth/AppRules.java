package platform.keycloak.auth;

import java.net.URI;
import java.net.URISyntaxException;
import java.util.ArrayList;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.regex.Pattern;

/**
 * Правила создания приложения проекта из админки (платформа 16.1.2, ADR 0036): проверка кода, названия, роли по умолчанию и адресов возврата и описание области токена
 * {@code {app}-contract}. Без Keycloak: так правила проверяются быстрыми тестами. Плагин — последняя линия: сервис входа проверяет то же, но верить нужно этой проверке.
 */
final class AppRules {

    /** Роль realm: ею служебная учётка сервиса входа управляет приложениями (как manage-branding и manage-sign-in). */
    static final String MANAGE_ROLE = "manage-apps";

    static final String ACCESS_DENIED_ROLE = "access-denied";
    static final String CONTRACT_SUFFIX = "-contract";
    static final String WEB_SUFFIX = "-web";
    static final int MAX_WEB_URLS = 5;
    static final int MAX_NAME = 100;

    /** Код приложения и роли: строчная латиница, цифры, дефис; с буквы, на букву или цифру. */
    private static final Pattern CODE = Pattern.compile("^[a-z][a-z0-9-]{0,38}[a-z0-9]$");
    private static final Pattern ROLE = Pattern.compile("^[a-z][a-z0-9-]{0,61}[a-z0-9]$");

    /** Клиенты Keycloak и платформы: приложением с таким кодом не стать (чужой клиент или клиент входа сервиса). */
    private static final Set<String> RESERVED = Set.of(
        "auth-api", "auth-bff", "account", "account-console", "admin-cli", "broker", "realm-management",
        "security-admin-console", "admin-permissions", "master-realm");

    private AppRules() {
    }

    /** Итог проверки: значение или ошибка (field — к какому полю формы относится). */
    record Checked<T>(T value, String field, String message) {
        boolean ok() {
            return message == null;
        }

        static <T> Checked<T> of(T value) {
            return new Checked<>(value, null, null);
        }

        static <T> Checked<T> error(String field, String message) {
            return new Checked<>(null, field, message);
        }
    }

    static Checked<String> code(String code) {
        if (code == null || !CODE.matcher(code).matches()) {
            return Checked.error("code", "Код приложения — от 2 до 40 знаков: строчные латинские буквы, цифры и дефис, с буквы.");
        }
        if (RESERVED.contains(code) || code.endsWith(WEB_SUFFIX) || code.endsWith(CONTRACT_SUFFIX) || code.startsWith("service-account")) {
            return Checked.error("code", "Этот код зарезервирован: выберите другой (без суффиксов -web и -contract).");
        }
        return Checked.of(code);
    }

    static Checked<String> name(String name) {
        String trimmed = name == null ? "" : name.trim();
        if (trimmed.isEmpty() || trimmed.length() > MAX_NAME || trimmed.chars().anyMatch(c -> Character.isISOControl(c) || Character.getType(c) == Character.FORMAT)) {
            // FORMAT — невидимые знаки направления текста (U+202E и др.): ими можно визуально подделать название.
            return Checked.error("name", "Название — от 1 до " + MAX_NAME + " знаков, без управляющих и невидимых символов.");
        }
        return Checked.of(trimmed);
    }

    /** Роль по умолчанию — необязательна; пустая строка и null — нет роли. */
    static Checked<String> defaultRole(String role) {
        if (role == null || role.isBlank()) {
            return Checked.of(null);
        }
        String trimmed = role.trim();
        if (!ROLE.matcher(trimmed).matches() || ACCESS_DENIED_ROLE.equals(trimmed)) {
            return Checked.error("defaultRole", "Роль по умолчанию — строчные латинские буквы, цифры и дефис, с буквы (не access-denied).");
        }
        return Checked.of(trimmed);
    }

    /**
     * Адреса возврата: каждый приводится к «источнику» (схема, хост, порт), от него строится {@code источник/*}. Только https; http — для localhost и 127.0.0.1 (разработка).
     * Путь, запрос, фрагмент, логин, подстановки {@code *} и экзотические схемы отклоняются: широкий адрес возврата открывал бы кражу токенов.
     */
    static Checked<List<String>> webUrls(List<String> urls) {
        if (urls == null || urls.isEmpty()) {
            return Checked.of(List.of());
        }
        if (urls.size() > MAX_WEB_URLS) {
            return Checked.error("webUrls", "Адресов возврата не больше " + MAX_WEB_URLS + ".");
        }
        Set<String> origins = new LinkedHashSet<>();
        for (String raw : urls) {
            Checked<String> origin = origin(raw);
            if (!origin.ok()) {
                return Checked.error("webUrls", origin.message());
            }
            origins.add(origin.value());
        }
        return Checked.of(new ArrayList<>(origins));
    }

    private static Checked<String> origin(String raw) {
        String bad = "Адрес «" + (raw == null ? "" : raw) + "» не подходит: нужен вид https://app.example.com (без пути, параметров и *).";
        String value = raw == null ? "" : raw.trim(); // пробелы по краям — от вставки; внутри адреса пробел — ошибка
        if (value.isEmpty() || value.indexOf('*') >= 0 || value.chars().anyMatch(c -> Character.isWhitespace(c) || Character.isISOControl(c))) {
            return Checked.error("webUrls", bad);
        }
        URI uri;
        try {
            uri = new URI(value);
        } catch (URISyntaxException e) {
            return Checked.error("webUrls", bad);
        }
        String scheme = uri.getScheme() == null ? "" : uri.getScheme().toLowerCase(Locale.ROOT);
        String host = uri.getHost() == null ? "" : uri.getHost().toLowerCase(Locale.ROOT);
        if (value.chars().anyMatch(c -> c > 127)) {
            return Checked.error("webUrls", "Адрес «" + value + "» не подходит: домен с национальными буквами укажите в виде punycode (xn--…).");
        }
        boolean local = host.equals("localhost") || host.equals("127.0.0.1");
        String path = uri.getRawPath() == null ? "" : uri.getRawPath();
        if (host.isEmpty() || uri.getUserInfo() != null || uri.getRawQuery() != null || uri.getRawFragment() != null
            || !(path.isEmpty() || path.equals("/")) || !(scheme.equals("https") || (scheme.equals("http") && local))
            || (uri.getPort() != -1 && (uri.getPort() < 1 || uri.getPort() > 65535))) {
            return Checked.error("webUrls", scheme.equals("http") && !local
                ? "Адрес «" + value + "» не подходит: без https принимаются только localhost и 127.0.0.1."
                : bad);
        }
        // Порт по умолчанию отбрасывается: браузер шлёт адрес возврата без него, и с «:443» вход бы не прошёл.
        int port = uri.getPort();
        boolean standard = (scheme.equals("https") && port == 443) || (scheme.equals("http") && port == 80);
        return Checked.of(scheme + "://" + host + (port == -1 || standard ? "" : ":" + port));
    }

    /** Описание обработчика области токена. */
    record MapperSpec(String name, String type, Map<String, String> config) {
    }

    /**
     * Область токена приложения: роли и права его ролей (role, available_roles, permissions), свой режим в приложении (active_mode), телефон, адресат (aud).
     * Совпадает с областью «Менеджера 1С» в realm песочницы и с add-app.py (проверяет тест AppRulesTest).
     */
    static List<MapperSpec> contractMappers(String app) {
        Map<String, String> token = Map.of(
            "access.token.claim", "true", "id.token.claim", "false", "userinfo.token.claim", "true", "introspection.token.claim", "true");
        Map<String, String> roles = new java.util.HashMap<>(token);
        roles.put("roles.client", app);
        roles.put("mode.attribute", "active_mode." + app);
        Map<String, String> mode = attribute("active_mode." + app, "active_mode", token);
        Map<String, String> phone = attribute("phone", "phone", token);
        Map<String, String> audience = Map.of(
            "included.custom.audience", app, "access.token.claim", "true", "id.token.claim", "false", "introspection.token.claim", "true");
        return List.of(
            new MapperSpec("роли приложения (role, available_roles, permissions)", "platform-app-roles", roles),
            new MapperSpec("active_mode", "oidc-usermodel-attribute-mapper", mode),
            new MapperSpec("phone", "oidc-usermodel-attribute-mapper", phone),
            new MapperSpec("audience", "oidc-audience-mapper", audience));
    }

    private static Map<String, String> attribute(String userAttribute, String claim, Map<String, String> token) {
        Map<String, String> config = new java.util.HashMap<>(token);
        config.put("user.attribute", userAttribute);
        config.put("claim.name", claim);
        config.put("jsonType.label", "String");
        config.put("multivalued", "false");
        return config;
    }

    static String contractScope(String app) {
        return app + CONTRACT_SUFFIX;
    }

    static String webClient(String app) {
        return app + WEB_SUFFIX;
    }

    static String contractDescription(String name) {
        return "Контракт токена «" + name + "»: role, available_roles, permissions, active_mode (свой режим в приложении), phone, aud";
    }
}
