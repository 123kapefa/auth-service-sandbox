package platform.keycloak.auth;

import java.net.InetAddress;
import java.net.URI;
import java.net.URISyntaxException;
import java.net.UnknownHostException;
import java.util.LinkedHashSet;
import java.util.Locale;
import java.util.Set;
import java.util.function.Function;
import java.util.regex.Pattern;

/**
 * Правила настройки Госуслуг (ЕСИА) из админки (платформа 18.2, ADR 0038): мнемоника системы, адрес сервиса подписи, токен сервиса подписи, хэш сертификата, среда. Без Keycloak: так правила
 * проверяются быстрыми тестами. Плагин — последняя линия: сервис входа проверяет то же, но верить нужно этой проверке.
 */
final class EsiaRules {

    static final String ENV_TEST = "test";
    static final String ENV_PROD = "prod";

    static final int MAX_MNEMONIC = 100;
    static final int MIN_TOKEN = 16;
    static final int MAX_TOKEN = 500;

    private static final String TEST_BASE = "https://esia-portal1.test.gosuslugi.ru";
    private static final Pattern MNEMONIC = Pattern.compile("^[A-Za-z0-9._-]+$");
    /** Хэш сертификата по ГОСТ Р 34.11-2012: 256 бит (64 знака) или 512 бит (128 знаков), шестнадцатеричный. */
    private static final Pattern HASH = Pattern.compile("^(?:[0-9A-Fa-f]{64}|[0-9A-Fa-f]{128})$");
    private static final Pattern TOKEN = Pattern.compile("^[\\x21-\\x7E]+$");
    private EsiaRules() {
    }

    /** Адреса ЕСИА выбранной среды. */
    record Urls(String authorization, String token, String api) {
    }

    static AppRules.Checked<String> mnemonic(String value) {
        String trimmed = value == null ? "" : value.trim();
        if (trimmed.isEmpty() || trimmed.length() > MAX_MNEMONIC || !MNEMONIC.matcher(trimmed).matches()) {
            return AppRules.Checked.error("clientId", "Мнемоника системы — до " + MAX_MNEMONIC + " знаков: латинские буквы, цифры, точка, дефис и подчёркивание.");
        }
        return AppRules.Checked.of(trimmed);
    }

    /** Хэш приводится к верхнему регистру — так его принимает ЕСИА. */
    static AppRules.Checked<String> certificateHash(String value) {
        String trimmed = value == null ? "" : value.trim();
        if (!HASH.matcher(trimmed).matches()) {
            return AppRules.Checked.error("certificateHash", "Хэш сертификата — 64 или 128 шестнадцатеричных знаков (ГОСТ Р 34.11-2012).");
        }
        return AppRules.Checked.of(trimmed.toUpperCase(Locale.ROOT));
    }

    static AppRules.Checked<String> environment(String value) {
        String normalized = value == null ? "" : value.trim().toLowerCase(Locale.ROOT);
        if (!ENV_TEST.equals(normalized) && !ENV_PROD.equals(normalized)) {
            return AppRules.Checked.error("environment", "Среда — «test» (тестовая) или «prod» (промышленная).");
        }
        return AppRules.Checked.of(normalized);
    }

    /** Токен сервиса подписи, как секрет: не обрезается, печатные знаки ASCII без пробелов, без «${» (ссылка на хранилище секретов Keycloak). */
    static AppRules.Checked<String> signerToken(String value) {
        if (value == null || value.length() < MIN_TOKEN || value.length() > MAX_TOKEN || !TOKEN.matcher(value).matches() || value.contains("${")) {
            return AppRules.Checked.error("signerToken", "Токен сервиса подписи — от " + MIN_TOKEN + " до " + MAX_TOKEN + " знаков без пробелов и управляющих символов.");
        }
        return AppRules.Checked.of(value);
    }

    /**
     * Адрес сервиса подписи. Сервис входа (Keycloak) сам ходит по нему, поэтому адрес — вход в нашу сеть: нельзя заставить его опрашивать служебные адреса.
     * Только http(s) без логина, параметров и фрагмента; не localhost, не loopback, не link-local (там метаданные облака), не «любой» адрес. http — только во внутренней сети:
     * IP из частных диапазонов или имя, которое оператор явно разрешил списком хостов (allowed, окружение Keycloak {@code PLATFORM_ESIA_SIGNER_HOSTS}); публичный адрес — только https.
     * Имена без точки сами по себе не считаются внутренними: {@code metadata}, {@code ip6-localhost} и имена служб кластера указывали бы на что угодно. Список, если задан, сужает любые адреса.
     * Имя (не литерал) дополнительно проверяется по тому, во что оно разрешается: {@link #resolvedSafe}.
     */
    static AppRules.Checked<String> signerUrl(String value, Set<String> allowed) {
        String bad = "Адрес сервиса подписи не подходит: нужен вид https://signer.example.com/sign (http — только во внутренней сети).";
        String trimmed = value == null ? "" : value.trim();
        if (trimmed.isEmpty() || trimmed.length() > 300 || trimmed.chars().anyMatch(c -> Character.isWhitespace(c) || Character.isISOControl(c))) {
            return AppRules.Checked.error("signerUrl", bad);
        }
        URI uri;
        try {
            uri = new URI(trimmed);
        } catch (URISyntaxException e) {
            return AppRules.Checked.error("signerUrl", bad);
        }
        String scheme = uri.getScheme() == null ? "" : uri.getScheme().toLowerCase(Locale.ROOT);
        String host = uri.getHost() == null ? "" : uri.getHost().toLowerCase(Locale.ROOT).replaceAll("\\.+$", "");
        if (host.isEmpty() || uri.getUserInfo() != null || uri.getRawQuery() != null || uri.getRawFragment() != null
            || !(scheme.equals("https") || scheme.equals("http")) || (uri.getPort() != -1 && (uri.getPort() < 1 || uri.getPort() > 65535))) {
            return AppRules.Checked.error("signerUrl", bad);
        }
        if (host.equals("localhost") || host.endsWith(".localhost")) {
            return AppRules.Checked.error("signerUrl", "Адрес сервиса подписи не может указывать на сам сервер входа (localhost).");
        }
        boolean literal = host.startsWith("[") || host.matches("^[0-9.]+$");
        boolean internal = !literal && allowed != null && allowed.contains(host);
        if (literal) {
            InetAddress address = literalAddress(host);
            if (address == null) {
                return AppRules.Checked.error("signerUrl", bad);
            }
            if (isServiceAddress(address)) {
                return AppRules.Checked.error("signerUrl", "Адрес сервиса подписи не может указывать на служебные адреса сервера (loopback, link-local).");
            }
            internal = address.isSiteLocalAddress() || isUniqueLocal(address);
        }
        if (scheme.equals("http") && !internal) {
            return AppRules.Checked.error("signerUrl", "Публичный адрес сервиса подписи — только по https; http допустим только во внутренней сети.");
        }
        if (allowed != null && !allowed.isEmpty() && !allowed.contains(host)) {
            return AppRules.Checked.error("signerUrl", "Этот хост не разрешён оператором сервера входа для сервиса подписи.");
        }
        return AppRules.Checked.of(trimmed);
    }

    /** Служебные адреса, куда сервису входа ходить нельзя: loopback, link-local (метаданные облака), «любой», multicast, 0.0.0.0/8 и 100.64.0.0/10 (общий адрес провайдеров). */
    static boolean isServiceAddress(InetAddress address) {
        if (address.isLoopbackAddress() || address.isLinkLocalAddress() || address.isAnyLocalAddress() || address.isMulticastAddress()) {
            return true;
        }
        byte[] bytes = address.getAddress();
        return bytes.length == 4 && (bytes[0] == 0 || ((bytes[0] & 0xFF) == 100 && (bytes[1] & 0xC0) == 0x40));
    }

    /**
     * Во что разрешается имя сервиса подписи: если хоть один адрес — служебный, адрес не годится (имя, ведущее на loopback или метаданные облака, обходило бы проверку по литералам).
     * Разрешение — в момент проверки, а не соединения: от подмены ответа DNS между ними защищает только список хостов у оператора. Литералы разобраны выше и здесь не проверяются.
     */
    static AppRules.Checked<String> resolvedSafe(String host, Function<String, InetAddress[]> resolver) {
        boolean literal = host.startsWith("[") || host.matches("^[0-9.]+$");
        if (literal) {
            return AppRules.Checked.of(host);
        }
        try {
            for (InetAddress address : resolver.apply(host)) {
                if (isServiceAddress(address)) {
                    return AppRules.Checked.error("signerUrl", "Имя сервиса подписи указывает на служебный адрес сервера (loopback, link-local и т. п.).");
                }
            }
            return AppRules.Checked.of(host);
        } catch (RuntimeException e) {
            return AppRules.Checked.error("signerUrl", "Не удалось определить адрес сервиса подписи по имени.");
        }
    }

    /** Полная проверка адреса там, где его используют: литералы и политика ({@link #signerUrl}), затем разрешение имени ({@link #resolvedSafe}). */
    static AppRules.Checked<String> signerEndpoint(String value, Set<String> allowed) {
        AppRules.Checked<String> checked = signerUrl(value, allowed);
        if (!checked.ok()) {
            return checked;
        }
        String host = URI.create(checked.value()).getHost().toLowerCase(Locale.ROOT).replaceAll("\\.+$", "");
        AppRules.Checked<String> resolved = resolvedSafe(host, name -> {
            try {
                return InetAddress.getAllByName(name);
            } catch (UnknownHostException e) {
                throw new IllegalStateException(e);
            }
        });
        return resolved.ok() ? checked : AppRules.Checked.error(resolved.field(), resolved.message());
    }

    private static InetAddress literalAddress(String host) {
        try {
            String raw = host.startsWith("[") && host.endsWith("]") ? host.substring(1, host.length() - 1) : host;
            // Только литералы: имя тут не разрешается (DNS не трогаем).
            if (!raw.matches("^[0-9a-fA-F:.]+$")) {
                return null;
            }
            return InetAddress.getByName(raw);
        } catch (java.net.UnknownHostException | RuntimeException e) {
            return null;
        }
    }

    private static boolean isUniqueLocal(InetAddress address) {
        byte[] bytes = address.getAddress();
        return bytes.length == 16 && (bytes[0] & 0xFE) == 0xFC;
    }

    /** Адреса ЕСИА среды. */
    static Urls urls(String environment) {
        String base = ENV_TEST.equals(environment) ? TEST_BASE : EsiaConfig.DEFAULT_BASE;
        return new Urls(base + "/aas/oauth2/v2/ac", base + "/aas/oauth2/v3/te", base);
    }

    /** Список разрешённых хостов сервиса подписи из строки «a,b» (пусто — без ограничения). */
    static Set<String> allowedHosts(String raw) {
        if (raw == null || raw.isBlank()) {
            return Set.of();
        }
        Set<String> hosts = new LinkedHashSet<>();
        for (String part : raw.split(",")) {
            String host = part.trim().toLowerCase(Locale.ROOT);
            if (!host.isEmpty()) {
                hosts.add(host);
            }
        }
        return hosts;
    }
}
