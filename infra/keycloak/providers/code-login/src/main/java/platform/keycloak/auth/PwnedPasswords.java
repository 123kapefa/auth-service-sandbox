package platform.keycloak.auth;

import java.io.IOException;
import java.net.URI;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.net.http.HttpTimeoutException;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.time.Clock;
import java.time.Duration;
import java.util.LinkedHashMap;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.TimeoutException;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicLong;
import java.util.regex.Pattern;

import org.jboss.logging.Logger;

/**
 * Проверка пароля по базе утёкших паролей Have I Been Pwned методом k-анонимности: наружу уходят только первые 5 символов
 * SHA-1 пароля (GET {url}/range/{префикс}), в ответ приходят «ХВОСТ:число» всех хешей с этим префиксом, хвост сверяем у себя.
 * Сам пароль и полный хеш никуда не уходят и в лог не попадают.
 *
 * <ul>
 *   <li>Пароль считается утёкшим, если число появлений в утечках ≥ {@link #THRESHOLD}.</li>
 *   <li>Запрос с заголовком Add-Padding: true — ответ дополнен строками с нулём, по размеру нельзя угадать префикс.</li>
 *   <li>Сервис недоступен, ответил не 200 или непонятно, не уложился в {@link #TIMEOUT} — {@link Result#ERROR}: вызывающий
 *       пароль принимает (чужой сбой не закрывает людям смену пароля). {@link #TIMEOUT} — общий срок на весь запрос, включая
 *       чтение тела (медленное тело не держит поток дольше); тело больше {@link #MAX_BODY} байт — сбой.</li>
 *   <li>Предохранитель: после сбоя в течение {@link #FAILURE_PAUSE} сервис не вызывается вовсе — проверки сразу дают
 *       {@link Result#ERROR} (пароль принимается), а в лог один раз за интервал уходит WARN с кратким кодом причины
 *       (timeout, http_429, http_5xx, http_4xx, redirect, bad_response, io_error) — без адреса, пароля и хеша. Уже кэшированные
 *       префиксы отвечают и во время паузы.</li>
 *   <li>Удачные ответы кэшируются по префиксу на {@link #CACHE_TTL}, не больше {@link #CACHE_SIZE} префиксов.</li>
 * </ul>
 */
final class PwnedPasswords {

    /** Пароль отклоняем, если он встречается в утечках не меньше стольких раз. */
    static final int THRESHOLD = 1;
    static final int PREFIX_LENGTH = 5;
    /** Общий срок запроса к сервису, включая чтение тела. */
    static final Duration TIMEOUT = Duration.ofSeconds(2);
    /** После сбоя сервис не вызывается столько времени: проверки сразу принимают пароль. */
    static final Duration FAILURE_PAUSE = Duration.ofSeconds(60);
    /** Ответ по префиксу — десятки килобайт; больше мегабайта — не тот сервис или атака. */
    static final int MAX_BODY = 1024 * 1024;
    static final Duration CACHE_TTL = Duration.ofMinutes(10);
    static final int CACHE_SIZE = 1000;
    /** Адрес сервиса по умолчанию. */
    static final String DEFAULT_URL = "https://api.pwnedpasswords.com";

    private static final int SUFFIX_LENGTH = 35;
    private static final Pattern LINE = Pattern.compile("[0-9A-F]{35}:\\d{1,18}");

    enum Result { CLEAN, PWNED, ERROR }

    /** Откуда берём ответ range для префикса: тело ответа 200; всё остальное — IOException (Failure — с кодом причины). */
    interface Source {
        String range(String prefix) throws IOException;
    }

    /** Сбой источника с кодом причины для лога. */
    static final class Failure extends IOException {
        private static final long serialVersionUID = 1L;
        private final String reason;

        Failure(String reason) {
            super(reason);
            this.reason = reason;
        }

        String reason() {
            return reason;
        }
    }

    private static final Logger LOG = Logger.getLogger(PwnedPasswords.class);

    /** Запись кэша: хвосты (по 35 символов подряд) тех хешей префикса, что встречаются в утечках не меньше порога раз. */
    private record Cached(String suffixes, long at) {
    }

    private final Source source;
    private final Clock clock;
    private final Duration ttl;
    private final Map<String, Cached> cache;
    /** До какого момента (мс часов) сервис не вызывается после сбоя; 0 — предохранитель закрыт. */
    private final AtomicLong pausedUntil = new AtomicLong();
    /** Сколько раз писали WARN о сбое (для тестов: раз за паузу, а не на каждую проверку). */
    final AtomicInteger warnings = new AtomicInteger();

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

    /** Боевой источник — для проверки сетевого поведения тестами. */
    static Source http(String url) {
        return new HttpSource(url);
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

    /** Адрес годится: http или https, есть хост, нет пробелов и логина («false», «none», опечатки без схемы — не адрес). */
    static boolean isValidUrl(String url) {
        if (url == null || url.chars().anyMatch(Character::isWhitespace)) {
            return false;
        }
        try {
            URI uri = URI.create(url);
            return ("http".equals(uri.getScheme()) || "https".equals(uri.getScheme())) && uri.getHost() != null && uri.getUserInfo() == null;
        } catch (IllegalArgumentException e) {
            return false;
        }
    }

    Result check(String password) {
        String hash = sha1(password);
        String prefix = hash.substring(0, PREFIX_LENGTH);
        String suffix = hash.substring(PREFIX_LENGTH);
        String suffixes = cached(prefix);
        if (suffixes == null) {
            if (clock.millis() < pausedUntil.get()) {
                return Result.ERROR; // предохранитель: недавний сбой, сервис не трогаем
            }
            try {
                suffixes = parse(source.range(prefix));
            } catch (IOException | RuntimeException e) {
                failed(reason(e));
                return Result.ERROR;
            }
            synchronized (cache) {
                cache.put(prefix, new Cached(suffixes, clock.millis()));
            }
        }
        return contains(suffixes, suffix) ? Result.PWNED : Result.CLEAN;
    }

    // Пауза на FAILURE_PAUSE; WARN — один раз за интервал: пишет тот поток, что закрыл предохранитель (у остальных, упавших одновременно, сравнение не пройдёт).
    private void failed(String reason) {
        long now = clock.millis();
        long previous = pausedUntil.get();
        long until = now + FAILURE_PAUSE.toMillis();
        if (previous <= now && pausedUntil.compareAndSet(previous, until)) {
            warnings.incrementAndGet();
            LOG.warnf("Проверка паролей по базам утечек недоступна (%s): следующие %d с пароли принимаются без проверки",
                reason, FAILURE_PAUSE.toSeconds());
        } else {
            pausedUntil.accumulateAndGet(until, Math::max);
        }
    }

    /** Краткий код причины сбоя для лога: без адреса, пароля и хеша. */
    static String reason(Exception e) {
        if (e instanceof Failure failure) {
            return failure.reason();
        }
        if (e instanceof TimeoutException || e instanceof HttpTimeoutException) {
            return "timeout";
        }
        if (e instanceof BadResponse) {
            return "bad_response";
        }
        return e instanceof IOException ? "io_error" : "bad_response";
    }

    /** Тело ответа как строка, не больше limit байт: больше — ошибка приёма (сообщение «exceeds»), соединение закрывается. */
    private static final class LimitedBody implements HttpResponse.BodySubscriber<String> {

        private final int limit;
        private final java.io.ByteArrayOutputStream bytes = new java.io.ByteArrayOutputStream();
        private final CompletableFuture<String> result = new CompletableFuture<>();
        private java.util.concurrent.Flow.Subscription subscription;

        LimitedBody(int limit) {
            this.limit = limit;
        }

        @Override
        public CompletableFuture<String> getBody() {
            return result;
        }

        @Override
        public void onSubscribe(java.util.concurrent.Flow.Subscription subscription) {
            this.subscription = subscription;
            subscription.request(Long.MAX_VALUE);
        }

        @Override
        public void onNext(java.util.List<java.nio.ByteBuffer> items) {
            for (java.nio.ByteBuffer item : items) {
                if (bytes.size() + item.remaining() > limit) {
                    subscription.cancel();
                    result.completeExceptionally(new IOException("Body exceeds " + limit + " bytes"));
                    return;
                }
                byte[] chunk = new byte[item.remaining()];
                item.get(chunk);
                bytes.write(chunk, 0, chunk.length);
            }
        }

        @Override
        public void onError(Throwable throwable) {
            result.completeExceptionally(throwable);
        }

        @Override
        public void onComplete() {
            result.complete(bytes.toString(StandardCharsets.UTF_8));
        }
    }

    /** Ответ не тот: непонятные строки или слишком большое тело. */
    static final class BadResponse extends IOException {
        private static final long serialVersionUID = 1L;

        BadResponse(String message) {
            super(message);
        }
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
                throw new BadResponse("Непонятный ответ сервиса проверки паролей");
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

    /**
     * Боевой источник: GET {url}/range/{префикс}. Срок {@link #TIMEOUT} — на весь запрос вместе с телом: ждём асинхронный результат, по истечении
     * срока отменяем запрос (соединение закрывается). Редиректы не идут. Тело читается не больше {@link #MAX_BODY} байт.
     */
    private static final class HttpSource implements Source {

        private final HttpClient client = HttpClient.newBuilder()
            .connectTimeout(TIMEOUT)
            .followRedirects(HttpClient.Redirect.NEVER)
            .build();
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
            // Тело читаем только у 200: у ошибок оно не нужно. Лишнее сверх MAX_BODY обрывает приём с ошибкой.
            HttpResponse.BodyHandler<String> handler = info -> info.statusCode() == 200
                ? new LimitedBody(MAX_BODY)
                : HttpResponse.BodySubscribers.replacing("");
            CompletableFuture<HttpResponse<String>> future = client.sendAsync(request, handler);
            try {
                HttpResponse<String> response = future.get(TIMEOUT.toMillis(), TimeUnit.MILLISECONDS);
                throwIfNotOk(response.statusCode());
                return response.body();
            } catch (TimeoutException e) {
                throw new Failure("timeout");
            } catch (ExecutionException e) {
                Throwable cause = e.getCause();
                if (cause instanceof HttpTimeoutException) {
                    throw new Failure("timeout");
                }
                if (cause instanceof IOException io && String.valueOf(io.getMessage()).contains("exceeds")) {
                    throw new Failure("bad_response"); // тело больше MAX_BODY
                }
                throw new Failure("io_error");
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
                throw new Failure("io_error");
            } finally {
                future.cancel(true); // срок вышел или всё прочитано — в любом случае закрыть запрос
            }
        }

        private static void throwIfNotOk(int status) throws Failure {
            if (status == 200) {
                return;
            }
            if (status >= 300 && status < 400) {
                throw new Failure("redirect");
            }
            if (status == 429) {
                throw new Failure("http_429");
            }
            throw new Failure(status >= 500 ? "http_5xx" : "http_4xx");
        }
    }
}
