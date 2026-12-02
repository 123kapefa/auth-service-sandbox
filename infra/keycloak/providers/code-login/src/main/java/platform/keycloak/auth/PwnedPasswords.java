package platform.keycloak.auth;

import java.io.IOException;
import java.net.URI;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.time.Clock;
import java.time.Duration;
import java.util.LinkedHashMap;
import java.util.Locale;
import java.util.Map;
import java.util.regex.Pattern;

/**
 * Проверка пароля по базе утёкших паролей Have I Been Pwned методом k-анонимности: наружу уходят только первые 5 символов
 * SHA-1 пароля (GET {url}/range/{префикс}), в ответ приходят «ХВОСТ:число» всех хешей с этим префиксом, хвост сверяем у себя.
 * Сам пароль и полный хеш никуда не уходят и в лог не попадают.
 *
 * <ul>
 *   <li>Пароль считается утёкшим, если число появлений в утечках ≥ {@link #THRESHOLD}.</li>
 *   <li>Запрос с заголовком Add-Padding: true — ответ дополнен строками с нулём, по размеру нельзя угадать префикс.</li>
 *   <li>Сервис недоступен, ответил не 200 или непонятно, не уложился в {@link #TIMEOUT} — {@link Result#ERROR}: вызывающий
 *       пароль принимает (чужой сбой не закрывает людям смену пароля).</li>
 *   <li>Удачные ответы кэшируются по префиксу на {@link #CACHE_TTL}, не больше {@link #CACHE_SIZE} префиксов.</li>
 * </ul>
 */
final class PwnedPasswords {

    /** Пароль отклоняем, если он встречается в утечках не меньше стольких раз. */
    static final int THRESHOLD = 1;
    static final int PREFIX_LENGTH = 5;
    static final Duration TIMEOUT = Duration.ofSeconds(2);
    static final Duration CACHE_TTL = Duration.ofMinutes(10);
    static final int CACHE_SIZE = 1000;
    /** Адрес сервиса по умолчанию. */
    static final String DEFAULT_URL = "https://api.pwnedpasswords.com";

    private static final int SUFFIX_LENGTH = 35;
    private static final Pattern LINE = Pattern.compile("[0-9A-F]{35}:\\d{1,18}");

    enum Result { CLEAN, PWNED, ERROR }

    /** Откуда берём ответ range для префикса: тело ответа 200; всё остальное — IOException. */
    interface Source {
        String range(String prefix) throws IOException;
    }

    /** Запись кэша: хвосты (по 35 символов подряд) тех хешей префикса, что встречаются в утечках не меньше порога раз. */
    private record Cached(String suffixes, long at) {
    }

    private final Source source;
    private final Clock clock;
    private final Duration ttl;
    private final Map<String, Cached> cache;

    PwnedPasswords(Source source, Clock clock, Duration ttl, int cacheSize) {
        this.source = source;
        this.clock = clock;
        this.ttl = ttl;
        this.cache = new LinkedHashMap<>(16, 0.75f, true) {
            @Override
            protected boolean removeEldestEntry(Map.Entry<String, Cached> eldest) {
                return size() > cacheSize;
            }
        };
    }

    static PwnedPasswords create(String url) {
        return new PwnedPasswords(new HttpSource(url), Clock.systemUTC(), CACHE_TTL, CACHE_SIZE);
    }

    /** Значение настройки адреса: пусто или off (в любом регистре) — проверка выключена (закрытая сеть); не задано — настоящий сервис. */
    static String resolveUrl(String configured) {
        if (configured == null) {
            return DEFAULT_URL;
        }
        String value = configured.strip();
        if (value.isEmpty() || value.equalsIgnoreCase("off")) {
            return null;
        }
        return value.replaceAll("/+$", "");
    }

    Result check(String password) {
        String hash = sha1(password);
        String prefix = hash.substring(0, PREFIX_LENGTH);
        String suffix = hash.substring(PREFIX_LENGTH);
        String suffixes = cached(prefix);
        if (suffixes == null) {
            try {
                suffixes = parse(source.range(prefix));
            } catch (IOException | RuntimeException e) {
                return Result.ERROR;
            }
            synchronized (cache) {
                cache.put(prefix, new Cached(suffixes, clock.millis()));
            }
        }
        return contains(suffixes, suffix) ? Result.PWNED : Result.CLEAN;
    }

    /** SHA-1 пароля, 40 шестнадцатеричных символов в верхнем регистре. */
    static String sha1(String password) {
        try {
            byte[] digest = MessageDigest.getInstance("SHA-1").digest(password.getBytes(StandardCharsets.UTF_8));
            StringBuilder hex = new StringBuilder(40);
            for (byte b : digest) {
                hex.append(String.format(Locale.ROOT, "%02X", b));
            }
            return hex.toString();
        } catch (NoSuchAlgorithmException e) {
            throw new IllegalStateException("SHA-1 недоступен", e);
        }
    }

    /**
     * Ответ range → хвосты хешей, что встречаются не меньше {@link #THRESHOLD} раз, подряд по 35 символов (строки с нулём —
     * это добивка Add-Padding, пропускаются). Строка не вида «35 hex:число» — IOException: ответ не тот, считаем сбоем сервиса.
     */
    static String parse(String body) throws IOException {
        StringBuilder found = new StringBuilder();
        for (String raw : body.split("\r?\n")) {
            String line = raw.strip().toUpperCase(Locale.ROOT);
            if (line.isEmpty()) {
                continue;
            }
            if (!LINE.matcher(line).matches()) {
                throw new IOException("Непонятный ответ сервиса проверки паролей");
            }
            if (Long.parseLong(line.substring(SUFFIX_LENGTH + 1)) >= THRESHOLD) {
                found.append(line, 0, SUFFIX_LENGTH);
            }
        }
        return found.toString();
    }

    private static boolean contains(String suffixes, String suffix) {
        for (int at = 0; at + SUFFIX_LENGTH <= suffixes.length(); at += SUFFIX_LENGTH) {
            if (suffixes.startsWith(suffix, at)) {
                return true;
            }
        }
        return false;
    }

    private String cached(String prefix) {
        synchronized (cache) {
            Cached found = cache.get(prefix);
            if (found == null) {
                return null;
            }
            if (clock.millis() - found.at() >= ttl.toMillis()) {
                cache.remove(prefix);
                return null;
            }
            return found.suffixes();
        }
    }

    /** Боевой источник: GET {url}/range/{префикс}, таймаут {@link #TIMEOUT}. */
    private static final class HttpSource implements Source {

        private final HttpClient client = HttpClient.newBuilder().connectTimeout(TIMEOUT).build();
        private final String url;

        HttpSource(String url) {
            this.url = url;
        }

        @Override
        public String range(String prefix) throws IOException {
            HttpRequest request = HttpRequest.newBuilder(URI.create(url + "/range/" + prefix))
                .timeout(TIMEOUT)
                .header("Add-Padding", "true")
                .header("User-Agent", "platform-auth-password-check")
                .GET()
                .build();
            try {
                HttpResponse<String> response = client.send(request, HttpResponse.BodyHandlers.ofString(StandardCharsets.UTF_8));
                if (response.statusCode() != 200) {
                    throw new IOException("Сервис проверки паролей ответил " + response.statusCode());
                }
                return response.body();
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
                throw new IOException("Проверка пароля прервана", e);
            }
        }
    }
}
