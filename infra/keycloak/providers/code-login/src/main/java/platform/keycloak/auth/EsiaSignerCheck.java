package platform.keycloak.auth;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.URI;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.util.ArrayList;
import java.util.Base64;
import java.util.Collection;
import java.util.Date;
import java.util.HexFormat;
import java.util.List;
import java.util.Locale;
import java.util.Set;
import java.util.UUID;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.ScheduledFuture;
import java.util.concurrent.Semaphore;
import java.util.concurrent.TimeUnit;

import org.bouncycastle.cert.X509CertificateHolder;
import org.bouncycastle.cms.CMSProcessableByteArray;
import org.bouncycastle.cms.CMSSignedData;
import org.bouncycastle.cms.CMSSignerDigestMismatchException;
import org.bouncycastle.cms.CMSVerifierCertificateNotValidException;
import org.bouncycastle.cms.SignerInformation;
import org.bouncycastle.cms.jcajce.JcaSimpleSignerInfoVerifierBuilder;
import org.bouncycastle.crypto.Digest;
import org.bouncycastle.crypto.digests.GOST3411_2012_256Digest;
import org.bouncycastle.crypto.digests.GOST3411_2012_512Digest;
import org.bouncycastle.jce.provider.BouncyCastleProvider;
import org.bouncycastle.util.Store;

/**
 * Проверка подключения к Госуслугам без настоящего входа (платформа 18.2, ADR 0038): сервис подписи отвечает, подпись — корректная открепленная CMS по ГОСТ Р 34.10-2012 от нашего текста,
 * в ней есть сертификат, он действует, а его хэш совпадает с введённым. Это проверка нашей стороны (сервис подписи и сертификат): что ЕСИА знает мнемонику и принимает подпись, она не
 * доказывает — это показывает только настоящий вход. Наружу идут только короткие фиксированные сообщения: тело ответа сервиса подписи, текст исключений и токен — никогда; «недоступен»
 * и «ответил ошибкой» не различаются (иначе проверка стала бы сканером внутренней сети).
 */
final class EsiaSignerCheck {

    /** Не больше этого ответа сервиса подписи: подпись — килобайты; больше — не подпись (или попытка забить память). */
    static final int MAX_RESPONSE = 64 * 1024;

    /** Общий срок одного вызова (заголовки и чтение тела): сервис, отдающий тело по байту в минуту, не должен держать поток Keycloak. */
    static final Duration DEADLINE = Duration.ofSeconds(10);

    private static final Set<String> DIGEST_OIDS = Set.of("1.2.643.7.1.1.2.2", "1.2.643.7.1.1.2.3");
    private static final Set<String> SIGNATURE_OIDS = Set.of("1.2.643.7.1.1.3.2", "1.2.643.7.1.1.3.3", "1.2.643.7.1.1.1.1", "1.2.643.7.1.1.1.2");

    private static final HttpClient CLIENT = HttpClient.newBuilder().connectTimeout(Duration.ofSeconds(5)).followRedirects(HttpClient.Redirect.NEVER).build();
    /** Одновременно — не больше двух проверок: каждая держит поток запроса Keycloak до {@link #DEADLINE}. */
    private static final Semaphore SLOTS = new Semaphore(2);
    private static final ScheduledExecutorService WATCHDOG = Executors.newSingleThreadScheduledExecutor(task -> {
        Thread thread = new Thread(task, "esia-check-watchdog");
        thread.setDaemon(true);
        return thread;
    });
    private static final BouncyCastleProvider BC = new BouncyCastleProvider();

    private EsiaSignerCheck() {
    }

    /** Итог шага: ok — прошёл; warning — не влияет на результат; failed — ошибка. */
    record Step(String id, String status, String message) {
        static Step ok(String id, String message) {
            return new Step(id, "ok", message);
        }

        static Step failed(String id, String message) {
            return new Step(id, "failed", message);
        }
    }

    /** Итог проверки: ok — ни одного failed. */
    record Result(List<Step> steps) {
        boolean ok() {
            return steps.stream().noneMatch(step -> "failed".equals(step.status()));
        }
    }

    /**
     * @param signerUrl адрес сервиса подписи (политику адреса проверяет вызывающий: {@link EsiaRules#signerEndpoint})
     * @param token     токен сервиса подписи или null
     * @param certificateHash введённый хэш сертификата (64 или 128 шестнадцатеричных знаков)
     */
    static Result run(String signerUrl, String token, String certificateHash) {
        List<Step> steps = new ArrayList<>();
        if (!SLOTS.tryAcquire()) {
            steps.add(Step.failed("signer", "Проверка уже идёт: повторите через несколько секунд."));
            return new Result(steps);
        }
        try {
            String text = "esia-check:" + UUID.randomUUID();
            byte[] body = call(signerUrl, token, text, steps);
            if (body == null) {
                return new Result(steps);
            }
            steps.add(Step.ok("signer", "Сервис подписи ответил."));

            CMSSignedData data = parse(body, text, steps);
            SignerInformation signer = data == null ? null : signer(data, steps);
            if (signer == null) {
                return new Result(steps);
            }
            X509CertificateHolder certificate = certificate(data, signer);
            if (certificate == null) {
                steps.add(Step.failed("signature", "В подписи нет сертификата: без него подпись и хэш не проверить. Настройте сервис подписи так, чтобы он включал сертификат."));
                return new Result(steps);
            }
            if (verify(signer, certificate, steps) && valid(certificate, steps)) {
                compareHash(certificate, certificateHash, steps);
            }
            return new Result(steps);
        } finally {
            SLOTS.release();
        }
    }

    private static byte[] call(String url, String token, String text, List<Step> steps) {
        InputStream stream = null;
        ScheduledFuture<?> guard = null;
        try {
            HttpRequest.Builder request = HttpRequest.newBuilder(URI.create(url)).timeout(DEADLINE)
                .header("Content-Type", "text/plain; charset=UTF-8")
                .POST(HttpRequest.BodyPublishers.ofString(text, StandardCharsets.UTF_8));
            if (token != null && !token.isBlank()) {
                request.header("Authorization", "Bearer " + token);
            }
            HttpResponse<InputStream> response = CLIENT.send(request.build(), HttpResponse.BodyHandlers.ofInputStream());
            stream = response.body();
            final InputStream opened = stream;
            // Срок покрывает и чтение тела: по его истечении поток закрывается, и чтение падает.
            guard = WATCHDOG.schedule(() -> closeQuietly(opened), DEADLINE.toMillis(), TimeUnit.MILLISECONDS);
            if (response.statusCode() == 401 || response.statusCode() == 403) {
                steps.add(Step.failed("signer", "Сервис подписи не принял токен."));
                return null;
            }
            if (response.statusCode() != 200) {
                steps.add(Step.failed("signer", UNAVAILABLE));
                return null;
            }
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buffer = new byte[4096];
            int read;
            while ((read = stream.read(buffer)) != -1) {
                if (out.size() + read > MAX_RESPONSE) {
                    steps.add(Step.failed("signer", UNAVAILABLE));
                    return null;
                }
                out.write(buffer, 0, read);
            }
            return out.toByteArray();
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
            steps.add(Step.failed("signer", "Проверка прервана."));
            return null;
        } catch (IOException | RuntimeException e) {
            // Текст исключения не показываем: в нём бывают адреса и подробности внутренней сети.
            steps.add(Step.failed("signer", UNAVAILABLE));
            return null;
        } finally {
            if (guard != null) {
                guard.cancel(false);
            }
            closeQuietly(stream);
        }
    }

    private static final String UNAVAILABLE = "Сервис подписи недоступен или ответил не так, как нужно.";

    private static void closeQuietly(InputStream stream) {
        if (stream != null) {
            try {
                stream.close();
            } catch (IOException e) {
                // уже закрыт
            }
        }
    }

    private static CMSSignedData parse(byte[] body, String text, List<Step> steps) {
        try {
            byte[] der = Base64.getMimeDecoder().decode(new String(body, StandardCharsets.US_ASCII).trim());
            return new CMSSignedData(new CMSProcessableByteArray(text.getBytes(StandardCharsets.UTF_8)), der);
        } catch (Exception e) {
            steps.add(Step.failed("signature", "Ответ сервиса подписи — не подпись CMS в base64."));
            return null;
        }
    }

    private static SignerInformation signer(CMSSignedData data, List<Step> steps) {
        List<SignerInformation> signers = new ArrayList<>(data.getSignerInfos().getSigners());
        if (signers.size() != 1) {
            steps.add(Step.failed("signature", "В подписи должен быть один подписант, а их " + signers.size() + "."));
            return null;
        }
        SignerInformation signer = signers.get(0);
        if (!DIGEST_OIDS.contains(signer.getDigestAlgOID()) || !SIGNATURE_OIDS.contains(signer.getEncryptionAlgOID())) {
            steps.add(Step.failed("signature", "Подпись не по ГОСТ Р 34.10-2012 / 34.11-2012."));
            return null;
        }
        return signer;
    }

    @SuppressWarnings({"unchecked", "rawtypes"})
    private static X509CertificateHolder certificate(CMSSignedData data, SignerInformation signer) {
        Store store = data.getCertificates();
        Collection<?> matches = store.getMatches(signer.getSID());
        return matches.isEmpty() ? null : (X509CertificateHolder) matches.iterator().next();
    }

    private static boolean verify(SignerInformation signer, X509CertificateHolder certificate, List<Step> steps) {
        try {
            if (!signer.verify(new JcaSimpleSignerInfoVerifierBuilder().setProvider(BC).build(certificate))) {
                steps.add(Step.failed("signature", "Подпись не сходится с нашим текстом: сервис подписал не то или другим ключом."));
                return false;
            }
        } catch (CMSSignerDigestMismatchException e) {
            // Хэш в подписи — от другого текста: сервис подписал не то, что мы прислали.
            steps.add(Step.failed("signature", "Подпись не сходится с нашим текстом: сервис подписал не то или другим ключом."));
            return false;
        } catch (CMSVerifierCertificateNotValidException e) {
            // BouncyCastle сверяет срок сертификата со временем подписи: просроченный сертификат — отдельная понятная ошибка.
            steps.add(Step.failed("certificate", "Сертификат подписи не действует сейчас (срок действия)."));
            return false;
        } catch (Exception e) {
            steps.add(Step.failed("signature", "Подпись не удалось проверить."));
            return false;
        }
        steps.add(Step.ok("signature", "Подпись — открепленная CMS по ГОСТ Р 34.10-2012, сходится с нашим текстом."));
        return true;
    }

    /** ЕСИА отвергает просроченный сертификат: лучше узнать об этом здесь. */
    private static boolean valid(X509CertificateHolder certificate, List<Step> steps) {
        if (!certificate.isValidOn(new Date())) {
            steps.add(Step.failed("certificate", "Сертификат подписи не действует сейчас (срок действия)."));
            return false;
        }
        return true;
    }

    private static void compareHash(X509CertificateHolder certificate, String configured, List<Step> steps) {
        try {
            byte[] encoded = certificate.getEncoded();
            Digest digest = configured.length() == 128 ? new GOST3411_2012_512Digest() : new GOST3411_2012_256Digest();
            byte[] out = new byte[digest.getDigestSize()];
            digest.update(encoded, 0, encoded.length);
            digest.doFinal(out, 0);
            String actual = HexFormat.of().withUpperCase().formatHex(out);
            if (actual.equals(configured.toUpperCase(Locale.ROOT))) {
                steps.add(Step.ok("certificate", "Сертификат действует, хэш совпал с введённым."));
            } else {
                steps.add(Step.failed("certificate", "Хэш сертификата из подписи — " + actual + ", а введён другой. Проверьте, что считали хэш именно этого сертификата."));
            }
        } catch (Exception e) {
            steps.add(Step.failed("certificate", "Хэш сертификата сверить не удалось."));
        }
    }
}
