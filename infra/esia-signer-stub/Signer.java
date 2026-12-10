import com.sun.net.httpserver.HttpExchange;
import com.sun.net.httpserver.HttpServer;
import java.io.IOException;
import java.math.BigInteger;
import java.net.InetSocketAddress;
import java.nio.charset.StandardCharsets;
import java.security.KeyPair;
import java.security.KeyPairGenerator;
import java.security.Security;
import java.security.spec.ECGenParameterSpec;
import java.util.Base64;
import java.util.Date;
import java.util.HexFormat;
import org.bouncycastle.asn1.x500.X500Name;
import org.bouncycastle.cert.X509CertificateHolder;
import org.bouncycastle.cert.jcajce.JcaX509v3CertificateBuilder;
import org.bouncycastle.cms.CMSProcessableByteArray;
import org.bouncycastle.cms.CMSSignedDataGenerator;
import org.bouncycastle.cms.jcajce.JcaSignerInfoGeneratorBuilder;
import org.bouncycastle.crypto.digests.GOST3411_2012_256Digest;
import org.bouncycastle.jce.provider.BouncyCastleProvider;
import org.bouncycastle.operator.ContentSigner;
import org.bouncycastle.operator.jcajce.JcaContentSignerBuilder;
import org.bouncycastle.operator.jcajce.JcaDigestCalculatorProviderBuilder;

/**
 * Сервис подписи для стенда (песочница и CI): настоящая открепленная подпись CMS по ГОСТ Р 34.10-2012 ключом, который создаётся при запуске, — для проверки «Госуслуг из админки»
 * (ADR 0038). Заглушка Госуслуг (infra/idp-stub) подписывает своей схемой и CMS не отдаёт, поэтому проверку подключения она пройти не может.
 *
 *   POST /sign              — текст → подпись CMS в base64; если задан SIGNER_TOKEN — нужен заголовок Authorization: Bearer
 *   GET  /certificate-hash  — хэш сертификата (ГОСТ Р 34.11-2012, 256 бит, прописные) — то, что админ вводит в форму; ?mode=expired — хэш просроченного сертификата
 *   PUT  /mode              — режим для проверок: ok | nocert | expired | wrongtext | garbage | error
 *   GET  /health
 * Только для стенда: ключ одноразовый, токен — из окружения.
 */
public final class Signer {
    private static volatile String mode = "ok";
    private static String token;
    private static KeyPair validKeys;
    private static ContentSigner validSigner;
    private static X509CertificateHolder validCertificate;
    private static ContentSigner expiredSigner;
    private static X509CertificateHolder expiredCertificate;

    public static void main(String[] args) throws Exception {
        Security.addProvider(new BouncyCastleProvider());
        token = System.getenv("SIGNER_TOKEN");
        validKeys = keys();
        validSigner = signer(validKeys);
        validCertificate = certificate(validKeys, validSigner, "CN=Sandbox ESIA System", 86_400_000L * 365);
        KeyPair expiredKeys = keys();
        expiredSigner = signer(expiredKeys);
        expiredCertificate = certificate(expiredKeys, expiredSigner, "CN=Sandbox Expired", -86_400_000L);

        HttpServer server = HttpServer.create(new InetSocketAddress(8191), 0);
        server.createContext("/health", exchange -> reply(exchange, 200, "ok"));
        String validHash = hash(validCertificate);
        String expiredHash = hash(expiredCertificate);
        server.createContext("/certificate-hash", exchange -> reply(exchange, 200, "mode=expired".equals(exchange.getRequestURI().getQuery()) ? expiredHash : validHash));
        server.createContext("/mode", exchange -> {
            if (!"PUT".equals(exchange.getRequestMethod())) {
                reply(exchange, 405, "");
                return;
            }
            String requested = new String(exchange.getRequestBody().readNBytes(32), StandardCharsets.UTF_8).trim();
            if (!java.util.Set.of("ok", "nocert", "expired", "wrongtext", "garbage", "error").contains(requested)) {
                reply(exchange, 400, "неизвестный режим");
                return;
            }
            mode = requested;
            reply(exchange, 200, mode);
        });
        server.createContext("/sign", Signer::sign);
        server.start();
        System.out.println("[esia-signer-stub] слушает :8191, токен " + (token == null || token.isBlank() ? "не требуется" : "требуется"));
    }

    private static void sign(HttpExchange exchange) throws IOException {
        try {
            if (token != null && !token.isBlank() && !("Bearer " + token).equals(exchange.getRequestHeaders().getFirst("Authorization"))) {
                reply(exchange, 401, "нужен токен");
                return;
            }
            byte[] raw = exchange.getRequestBody().readNBytes(8193);
            if (raw.length > 8192) {
                reply(exchange, 413, "текст длиннее 8192 байт");
                return;
            }
            String text = new String(raw, StandardCharsets.UTF_8);
            switch (mode) {
                case "error" -> reply(exchange, 500, "внутренняя ошибка сервиса подписи");
                case "garbage" -> reply(exchange, 200, "это не подпись");
                case "wrongtext" -> reply(exchange, 200, cms("другой текст", validSigner, validCertificate, true));
                case "nocert" -> reply(exchange, 200, cms(text, validSigner, validCertificate, false));
                case "expired" -> reply(exchange, 200, cms(text, expiredSigner, expiredCertificate, true));
                default -> reply(exchange, 200, cms(text, validSigner, validCertificate, true));
            }
        } catch (Exception e) {
            reply(exchange, 500, "ошибка подписи");
        }
    }

    private static String cms(String text, ContentSigner signer, X509CertificateHolder certificate, boolean withCertificate) throws Exception {
        CMSSignedDataGenerator generator = new CMSSignedDataGenerator();
        generator.addSignerInfoGenerator(new JcaSignerInfoGeneratorBuilder(new JcaDigestCalculatorProviderBuilder().setProvider("BC").build()).build(signer, certificate));
        if (withCertificate) {
            generator.addCertificate(certificate);
        }
        return Base64.getEncoder().encodeToString(generator.generate(new CMSProcessableByteArray(text.getBytes(StandardCharsets.UTF_8)), false).getEncoded());
    }

    private static KeyPair keys() throws Exception {
        KeyPairGenerator generator = KeyPairGenerator.getInstance("ECGOST3410-2012", "BC");
        generator.initialize(new ECGenParameterSpec("Tc26-Gost-3410-12-256-paramSetA"));
        return generator.generateKeyPair();
    }

    private static ContentSigner signer(KeyPair keys) throws Exception {
        return new JcaContentSignerBuilder("GOST3411-2012-256WITHECGOST3410-2012-256").setProvider("BC").build(keys.getPrivate());
    }

    /** lifetimeMillis &lt; 0 — сертификат, срок которого уже вышел (для проверки «просрочен»). */
    private static X509CertificateHolder certificate(KeyPair keys, ContentSigner signer, String subject, long lifetimeMillis) throws Exception {
        X500Name name = new X500Name(subject);
        long now = System.currentTimeMillis();
        Date notBefore = new Date(lifetimeMillis < 0 ? now + 2 * lifetimeMillis : now - 3_600_000L);
        Date notAfter = new Date(lifetimeMillis < 0 ? now + lifetimeMillis : now + lifetimeMillis);
        return new JcaX509v3CertificateBuilder(name, BigInteger.valueOf(now), notBefore, notAfter, name, keys.getPublic()).build(signer);
    }

    private static String hash(X509CertificateHolder certificate) throws Exception {
        GOST3411_2012_256Digest digest = new GOST3411_2012_256Digest();
        byte[] encoded = certificate.getEncoded();
        byte[] out = new byte[digest.getDigestSize()];
        digest.update(encoded, 0, encoded.length);
        digest.doFinal(out, 0);
        return HexFormat.of().withUpperCase().formatHex(out);
    }

    private static void reply(HttpExchange exchange, int status, String body) throws IOException {
        byte[] bytes = body.getBytes(StandardCharsets.UTF_8);
        exchange.getResponseHeaders().set("Content-Type", "text/plain; charset=UTF-8");
        exchange.sendResponseHeaders(status, bytes.length == 0 ? -1 : bytes.length);
        if (bytes.length > 0) {
            exchange.getResponseBody().write(bytes);
        }
        exchange.close();
    }
}
