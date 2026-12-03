package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.IOException;
import java.io.OutputStream;
import java.net.InetSocketAddress;
import java.nio.charset.StandardCharsets;
import java.util.Arrays;

import com.sun.net.httpserver.HttpServer;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;

/** Сетевое поведение боевого источника на локальном HTTP-сервере: быстрый ответ, 429, 5xx, редирект, медленное тело, мусор, слишком большой ответ. */
class PwnedPasswordsHttpTest {

    private static final String LEAKED_SUFFIX = "1E4C9B93F3F0682250B6CF8331B7EE68FD8"; // SHA-1 «password» без префикса 5BAA6

    private HttpServer server;
    private String url;
    private volatile int status = 200;
    private volatile String body = LEAKED_SUFFIX + ":3730471\r\n";

    @BeforeEach
    void start() throws IOException {
        server = HttpServer.create(new InetSocketAddress("127.0.0.1", 0), 0);
        server.createContext("/range/", exchange -> {
            byte[] bytes = body.getBytes(StandardCharsets.UTF_8);
            if (status == 302) {
                exchange.getResponseHeaders().add("Location", "/elsewhere");
            }
            exchange.sendResponseHeaders(status, status == 200 ? bytes.length : -1);
            if (status == 200) {
                try (OutputStream out = exchange.getResponseBody()) {
                    out.write(bytes);
                }
            }
            exchange.close();
        });
        server.createContext("/elsewhere", exchange -> {
            byte[] bytes = (LEAKED_SUFFIX + ":1").getBytes(StandardCharsets.UTF_8);
            exchange.sendResponseHeaders(200, bytes.length);
            try (OutputStream out = exchange.getResponseBody()) {
                out.write(bytes);
            }
        });
        // Медленное тело: заголовки сразу, дальше по байту раз в 300 мс — дольше срока.
        server.createContext("/slow/range/", exchange -> {
            exchange.sendResponseHeaders(200, 0);
            try (OutputStream out = exchange.getResponseBody()) {
                for (int i = 0; i < 100; i++) {
                    out.write('A');
                    out.flush();
                    Thread.sleep(300);
                }
            } catch (IOException | InterruptedException e) {
                // клиент оборвал — так и нужно
            }
        });
        server.start();
        url = "http://127.0.0.1:" + server.getAddress().getPort();
    }

    @AfterEach
    void stop() {
        server.stop(0);
    }

    private String reasonOf(String base) {
        PwnedPasswords.Failure failure = assertThrows(PwnedPasswords.Failure.class, () -> PwnedPasswords.http(base).range("5BAA6"));
        return failure.reason();
    }

    @Test
    void fastAnswer_Ok_PasswordFound() throws IOException {
        assertEquals(PwnedPasswords.Result.PWNED, PwnedPasswords.create(url).check("password"));
        assertEquals(LEAKED_SUFFIX + ":3730471\r\n", PwnedPasswords.http(url).range("5BAA6"));
    }

    @Test
    void tooManyRequests_Http429_PasswordAccepted() {
        status = 429;

        assertEquals("http_429", reasonOf(url));
        assertEquals(PwnedPasswords.Result.ERROR, PwnedPasswords.create(url).check("password"));
    }

    @Test
    void serverError_Http5xx() {
        status = 503;

        assertEquals("http_5xx", reasonOf(url));
    }

    @Test
    void redirect_IsNotFollowed() {
        status = 302;

        assertEquals("redirect", reasonOf(url));
        assertEquals(PwnedPasswords.Result.ERROR, PwnedPasswords.create(url).check("password"));
    }

    @Test
    void slowBody_GivesUpByDeadline_PasswordAccepted() {
        long started = System.nanoTime();

        PwnedPasswords.Result result = PwnedPasswords.create(url + "/slow").check("password");

        long millis = (System.nanoTime() - started) / 1_000_000;
        assertEquals(PwnedPasswords.Result.ERROR, result);
        assertTrue(millis < PwnedPasswords.TIMEOUT.toMillis() + 1500, "ждали слишком долго: " + millis + " мс");
    }

    @Test
    void slowBody_ReasonIsTimeout() {
        assertEquals("timeout", reasonOf(url + "/slow"));
    }

    @Test
    void garbage_BadResponse_PasswordAccepted() {
        body = "<html>Bad gateway</html>";

        assertEquals(PwnedPasswords.Result.ERROR, PwnedPasswords.create(url).check("password"));
    }

    @Test
    void tooBigAnswer_Rejected_PasswordAccepted() {
        char[] line = (LEAKED_SUFFIX + ":1\r\n").toCharArray();
        StringBuilder big = new StringBuilder();
        while (big.length() < PwnedPasswords.MAX_BODY * 2) {
            big.append(line);
        }
        body = big.toString();

        assertEquals("bad_response", reasonOf(url));
        assertEquals(PwnedPasswords.Result.ERROR, PwnedPasswords.create(url).check("password"));
    }

    @Test
    void nothingListening_IoError() throws IOException {
        server.stop(0);

        assertEquals("io_error", reasonOf(url));
        server = HttpServer.create(new InetSocketAddress("127.0.0.1", 0), 0); // для @AfterEach
        server.start();
    }

    @Test
    void sourceIsUsedWithPrefixOnly() throws IOException {
        // Путь запроса — только /range/{5 символов}: ни пароль, ни хвост хеша наружу не уходят.
        String[] path = new String[1];
        server.createContext("/spy/range/", exchange -> {
            path[0] = exchange.getRequestURI().getPath();
            exchange.sendResponseHeaders(200, -1);
            exchange.close();
        });

        PwnedPasswords.create(url + "/spy").check("password");

        assertEquals("/spy/range/5BAA6", path[0]);
        assertTrue(!Arrays.toString(path).contains(LEAKED_SUFFIX));
    }
}
