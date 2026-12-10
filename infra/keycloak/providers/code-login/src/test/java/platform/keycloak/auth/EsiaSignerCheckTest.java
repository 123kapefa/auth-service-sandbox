package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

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
import java.util.List;
import java.util.function.BiFunction;

import com.sun.net.httpserver.HttpServer;

import org.bouncycastle.asn1.x500.X500Name;
import org.bouncycastle.cert.X509CertificateHolder;
import org.bouncycastle.cert.jcajce.JcaX509v3CertificateBuilder;
import org.bouncycastle.cms.CMSProcessableByteArray;
import org.bouncycastle.cms.CMSSignedData;
import org.bouncycastle.cms.CMSSignedDataGenerator;
import org.bouncycastle.cms.jcajce.JcaSignerInfoGeneratorBuilder;
import org.bouncycastle.crypto.digests.GOST3411_2012_256Digest;
import org.bouncycastle.jce.provider.BouncyCastleProvider;
import org.bouncycastle.operator.ContentSigner;
import org.bouncycastle.operator.jcajce.JcaContentSignerBuilder;
import org.bouncycastle.operator.jcajce.JcaDigestCalculatorProviderBuilder;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeAll;
import org.junit.jupiter.api.Test;

/** Проверка подключения Госуслуг: настоящая ГОСТ-подпись (ключ, сертификат и CMS строятся тут же BouncyCastle) и локальный «сервис подписи». */
class EsiaSignerCheckTest {

    private static KeyPair keys;
    private static ContentSigner contentSigner;
    private static X509CertificateHolder certificate;
    private static String certificateHash;

    private HttpServer server;

    @BeforeAll
    static void prepareKeys() throws Exception {
        Security.addProvider(new BouncyCastleProvider());
        KeyPairGenerator generator = KeyPairGenerator.getInstance("ECGOST3410-2012", "BC");
        generator.initialize(new ECGenParameterSpec("Tc26-Gost-3410-12-256-paramSetA"));
        keys = generator.generateKeyPair();
        contentSigner = new JcaContentSignerBuilder("GOST3411-2012-256WITHECGOST3410-2012-256").setProvider("BC").build(keys.getPrivate());
        X500Name name = new X500Name("CN=Test ESIA System");
        certificate = new JcaX509v3CertificateBuilder(name, BigInteger.ONE, new Date(System.currentTimeMillis() - 3600_000), new Date(System.currentTimeMillis() + 86_400_000), name, keys.getPublic())
            .build(contentSigner);
        GOST3411_2012_256Digest digest = new GOST3411_2012_256Digest();
        byte[] encoded = certificate.getEncoded();
        byte[] out = new byte[digest.getDigestSize()];
        digest.update(encoded, 0, encoded.length);
        digest.doFinal(out, 0);
        certificateHash = HexFormat.of().withUpperCase().formatHex(out);
    }

    @AfterEach
    void stop() {
        if (server != null) {
            server.stop(0);
        }
    }

    private static String sign(String text, boolean withCertificate) throws Exception {
        CMSSignedDataGenerator generator = new CMSSignedDataGenerator();
        generator.addSignerInfoGenerator(new JcaSignerInfoGeneratorBuilder(new JcaDigestCalculatorProviderBuilder().setProvider("BC").build()).build(contentSigner, certificate));
        if (withCertificate) {
            generator.addCertificate(certificate);
        }
        CMSSignedData data = generator.generate(new CMSProcessableByteArray(text.getBytes(StandardCharsets.UTF_8)), false);
        return Base64.getEncoder().encodeToString(data.getEncoded());
    }

    /** Локальный сервис подписи: handler получает (заголовок Authorization, текст) и возвращает [код, тело]. */
    private String signer(BiFunction<String, String, Object[]> handler) throws IOException {
        server = HttpServer.create(new InetSocketAddress("127.0.0.1", 0), 0);
        server.createContext("/sign", exchange -> {
            String text = new String(exchange.getRequestBody().readAllBytes(), StandardCharsets.UTF_8);
            Object[] answer = handler.apply(exchange.getRequestHeaders().getFirst("Authorization"), text);
            byte[] body = ((String) answer[1]).getBytes(StandardCharsets.UTF_8);
            exchange.sendResponseHeaders((Integer) answer[0], body.length == 0 ? -1 : body.length);
            if (body.length > 0) {
                exchange.getResponseBody().write(body);
            }
            exchange.close();
        });
        server.start();
        return "http://127.0.0.1:" + server.getAddress().getPort() + "/sign";
    }

    private static EsiaSignerCheck.Step step(EsiaSignerCheck.Result result, String id) {
        return result.steps().stream().filter(step -> step.id().equals(id)).reduce((first, second) -> second).orElseThrow();
    }

    @Test
    void validSigner_allStepsOk() throws Exception {
        String url = signer((auth, text) -> {
            try {
                return new Object[] {200, sign(text, true)};
            } catch (Exception e) {
                return new Object[] {500, ""};
            }
        });

        EsiaSignerCheck.Result result = EsiaSignerCheck.run(url, null, certificateHash);

        assertTrue(result.ok(), result.steps().toString());
        assertEquals(List.of("signer", "signature", "certificate"), result.steps().stream().map(EsiaSignerCheck.Step::id).toList());
        assertTrue(result.steps().stream().allMatch(step -> step.status().equals("ok")), result.steps().toString());
    }

    @Test
    void tokenIsSentAsBearer_andRejectedWithoutIt() throws Exception {
        String url = signer((auth, text) -> {
            if (!"Bearer correct-token-1234567890".equals(auth)) {
                return new Object[] {401, "no"};
            }
            try {
                return new Object[] {200, sign(text, true)};
            } catch (Exception e) {
                return new Object[] {500, ""};
            }
        });

        assertTrue(EsiaSignerCheck.run(url, "correct-token-1234567890", certificateHash).ok());
        EsiaSignerCheck.Result refused = EsiaSignerCheck.run(url, null, certificateHash);
        assertFalse(refused.ok());
        assertTrue(step(refused, "signer").message().contains("токен"));
    }

    @Test
    void signerError_failsWithStatus_neverEchoesBody() throws Exception {
        String url = signer((auth, text) -> new Object[] {500, "SECRET-INTERNAL-DETAILS"});

        EsiaSignerCheck.Result result = EsiaSignerCheck.run(url, "tok-tok-tok-tok-tok", certificateHash);

        assertFalse(result.ok());
        assertTrue(step(result, "signer").message().contains("недоступен"));
        assertFalse(result.steps().toString().contains("SECRET-INTERNAL-DETAILS"));
        assertFalse(result.steps().toString().contains("tok-tok-tok-tok-tok"));
    }

    @Test
    void unreachableSigner_fails_withoutExceptionDetails() {
        EsiaSignerCheck.Result result = EsiaSignerCheck.run("http://127.0.0.1:1/sign", null, certificateHash);

        assertFalse(result.ok());
        assertEquals("failed", step(result, "signer").status());
        assertFalse(step(result, "signer").message().contains("Connect"));
    }

    @Test
    void garbageAnswer_isNotASignature() throws Exception {
        String url = signer((auth, text) -> new Object[] {200, "this is not base64 cms"});

        EsiaSignerCheck.Result result = EsiaSignerCheck.run(url, null, certificateHash);

        assertFalse(result.ok());
        assertEquals("failed", step(result, "signature").status());
    }

    @Test
    void signatureOfAnotherText_isRejected() throws Exception {
        String url = signer((auth, text) -> {
            try {
                return new Object[] {200, sign("совсем другой текст", true)};
            } catch (Exception e) {
                return new Object[] {500, ""};
            }
        });

        EsiaSignerCheck.Result result = EsiaSignerCheck.run(url, null, certificateHash);

        assertFalse(result.ok());
        assertEquals("failed", step(result, "signature").status());
        assertTrue(step(result, "signature").message().contains("не сходится с нашим текстом"));
    }

    @Test
    void wrongCertificateHash_fails_andNamesTheRealOne() throws Exception {
        String url = signer((auth, text) -> {
            try {
                return new Object[] {200, sign(text, true)};
            } catch (Exception e) {
                return new Object[] {500, ""};
            }
        });

        EsiaSignerCheck.Result result = EsiaSignerCheck.run(url, null, "AB".repeat(32));

        assertFalse(result.ok());
        assertEquals("failed", step(result, "certificate").status());
        assertTrue(step(result, "certificate").message().contains(certificateHash));
    }

    @Test
    void lowerCaseHashIsStillCompared_asGivenByCaller() throws Exception {
        String url = signer((auth, text) -> {
            try {
                return new Object[] {200, sign(text, true)};
            } catch (Exception e) {
                return new Object[] {500, ""};
            }
        });

        assertTrue(EsiaSignerCheck.run(url, null, certificateHash.toLowerCase()).ok());
    }

    @Test
    void signatureWithoutCertificate_fails() throws Exception {
        String url = signer((auth, text) -> {
            try {
                return new Object[] {200, sign(text, false)};
            } catch (Exception e) {
                return new Object[] {500, ""};
            }
        });

        EsiaSignerCheck.Result result = EsiaSignerCheck.run(url, null, certificateHash);

        assertFalse(result.ok());
        assertEquals("failed", step(result, "signature").status());
        assertTrue(step(result, "signature").message().contains("нет сертификата"));
    }

    @Test
    void expiredCertificate_fails() throws Exception {
        java.security.KeyPairGenerator generator = java.security.KeyPairGenerator.getInstance("ECGOST3410-2012", "BC");
        generator.initialize(new ECGenParameterSpec("Tc26-Gost-3410-12-256-paramSetA"));
        KeyPair expiredKeys = generator.generateKeyPair();
        ContentSigner expiredSigner = new JcaContentSignerBuilder("GOST3411-2012-256WITHECGOST3410-2012-256").setProvider("BC").build(expiredKeys.getPrivate());
        X500Name name = new X500Name("CN=Expired");
        X509CertificateHolder expired = new JcaX509v3CertificateBuilder(name, BigInteger.TWO, new Date(System.currentTimeMillis() - 2 * 86_400_000L),
            new Date(System.currentTimeMillis() - 86_400_000L), name, expiredKeys.getPublic()).build(expiredSigner);
        String url = signer((auth, text) -> {
            try {
                CMSSignedDataGenerator generator2 = new CMSSignedDataGenerator();
                generator2.addSignerInfoGenerator(new JcaSignerInfoGeneratorBuilder(new JcaDigestCalculatorProviderBuilder().setProvider("BC").build()).build(expiredSigner, expired));
                generator2.addCertificate(expired);
                return new Object[] {200, Base64.getEncoder().encodeToString(generator2.generate(new CMSProcessableByteArray(text.getBytes(StandardCharsets.UTF_8)), false).getEncoded())};
            } catch (Exception e) {
                return new Object[] {500, ""};
            }
        });

        EsiaSignerCheck.Result result = EsiaSignerCheck.run(url, null, certificateHash);

        assertFalse(result.ok());
        assertEquals("failed", step(result, "certificate").status());
        assertTrue(step(result, "certificate").message().contains("срок"));
    }

    @Test
    void unavailableAndErrorStatus_lookTheSame_noScannerOracle() throws Exception {
        String serverError = signer((auth, text) -> new Object[] {500, "x"});
        String notFound = signer((auth, text) -> new Object[] {404, "x"});

        String unreachable = step(EsiaSignerCheck.run("http://127.0.0.1:1/sign", null, certificateHash), "signer").message();

        assertEquals(unreachable, step(EsiaSignerCheck.run(serverError, null, certificateHash), "signer").message());
        assertEquals(unreachable, step(EsiaSignerCheck.run(notFound, null, certificateHash), "signer").message());
    }

    @Test
    void slowBody_isCutOffByTheDeadline() throws Exception {
        server = HttpServer.create(new InetSocketAddress("127.0.0.1", 0), 0);
        server.createContext("/sign", exchange -> {
            exchange.sendResponseHeaders(200, 0);
            try {
                for (int i = 0; i < 30; i++) {
                    exchange.getResponseBody().write('A');
                    exchange.getResponseBody().flush();
                    Thread.sleep(1000);
                }
            } catch (Exception e) {
                // клиент ушёл — как и должно быть
            } finally {
                exchange.close();
            }
        });
        server.start();
        long started = System.nanoTime();

        EsiaSignerCheck.Result result = EsiaSignerCheck.run("http://127.0.0.1:" + server.getAddress().getPort() + "/sign", null, certificateHash);

        assertFalse(result.ok());
        assertTrue(java.time.Duration.ofNanos(System.nanoTime() - started).compareTo(EsiaSignerCheck.DEADLINE.plusSeconds(4)) < 0, "чтение тела должно обрываться по сроку");
    }

    @Test
    void hugeAnswer_isRejected() throws Exception {
        String url = signer((auth, text) -> new Object[] {200, "A".repeat(EsiaSignerCheck.MAX_RESPONSE + 10)});

        EsiaSignerCheck.Result result = EsiaSignerCheck.run(url, null, certificateHash);

        assertFalse(result.ok());
        assertEquals("failed", step(result, "signer").status());
    }
}
