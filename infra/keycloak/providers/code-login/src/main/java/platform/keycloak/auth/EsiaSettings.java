package platform.keycloak.auth;

import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.time.Instant;
import java.util.HexFormat;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.logging.Level;
import java.util.logging.Logger;

import jakarta.ws.rs.core.Response;

import org.keycloak.models.AuthenticationFlowModel;
import org.keycloak.models.IdentityProviderModel;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.ModelDuplicateException;
import org.keycloak.models.RealmModel;
import org.keycloak.services.Urls;
import org.keycloak.urls.UrlType;

/**
 * Госуслуги (ЕСИА) из админки (платформа 18.2, ADR 0038): сохранить настройки провайдера {@code esia}, показать состояние, проверить подключение. Провайдер создаётся выключенным; включить
 * выключенный можно только после проверки подключения по ТЕКУЩИМ значениям или явным обходом (он попадает в журнал). Проверка запоминается вместе с отпечатком проверенных значений
 * (мнемоника, адрес сервиса подписи, хэш, среда): любое другое значение — проверка недействительна, даже если её запись пережила гонку. Секретов у Госуслуг нет: ключ у сервиса подписи,
 * токен для вызова сервиса подписи — только на запись и не возвращается (хранится под clientSecret: Keycloak маскирует только его).
 */
final class EsiaSettings {

    static final String ESIA = "esia";
    static final String ENV_ALLOWED_HOSTS = "PLATFORM_ESIA_SIGNER_HOSTS";

    private static final Logger LOG = Logger.getLogger(EsiaSettings.class.getName());

    private static final String ATTR_ENVIRONMENT = "platform.esiaEnvironment";
    private static final String ATTR_CHECKED_AT = "platform.esiaCheckedAt";
    private static final String ATTR_CHECKED_FOR = "platform.esiaCheckedFor";

    private final KeycloakSession session;

    EsiaSettings(KeycloakSession session) {
        this.session = session;
    }

    /** Тело PUT providers/esia. Все поля необязательны при изменении; при создании нужны clientId, signerUrl, certificateHash и environment. */
    static final class SaveRequest {
        public String clientId;
        public String signerUrl;
        public String signerToken;
        public Boolean removeSignerToken;
        public String certificateHash;
        public String environment;
        public Boolean enabled;
        public Boolean skipCheck;
    }

    Response get(RealmModel realm) {
        return ok(realm, session.identityProviders().getByAlias(ESIA));
    }

    Response put(RealmModel realm, SaveRequest request) {
        if (request == null) {
            return ExternalLoginResource.invalid("clientId", "Тело запроса обязательно.");
        }
        IdentityProviderModel existing = session.identityProviders().getByAlias(ESIA);
        Set<String> allowedHosts = EsiaRules.allowedHosts(System.getenv(ENV_ALLOWED_HOSTS));

        // Пустое поле — «не менять»: у существующего провайдера остаётся прежнее; при создании нужны все четыре.
        String id = ExternalLoginRules.blankToNull(request.clientId);
        String url = ExternalLoginRules.blankToNull(request.signerUrl);
        String hash = ExternalLoginRules.blankToNull(request.certificateHash);
        String env = ExternalLoginRules.blankToNull(request.environment);
        String token = ExternalLoginRules.blankToNull(request.signerToken);
        AppRules.Checked<String> clientId = id == null && existing != null ? AppRules.Checked.of(null) : EsiaRules.mnemonic(id);
        AppRules.Checked<String> signerUrl = url == null && existing != null ? AppRules.Checked.of(null) : EsiaRules.signerEndpoint(url, allowedHosts);
        AppRules.Checked<String> certificateHash = hash == null && existing != null ? AppRules.Checked.of(null) : EsiaRules.certificateHash(hash);
        AppRules.Checked<String> environment = env == null && existing != null ? AppRules.Checked.of(null) : EsiaRules.environment(env);
        AppRules.Checked<String> signerToken = token == null ? AppRules.Checked.of(null) : EsiaRules.signerToken(token);
        for (AppRules.Checked<?> checked : List.of(clientId, signerUrl, certificateHash, environment, signerToken)) {
            if (!checked.ok()) {
                return ExternalLoginResource.invalid(checked.field(), checked.message());
            }
        }

        boolean removeToken = Boolean.TRUE.equals(request.removeSignerToken);
        String oldUrl = existing == null ? null : existing.getConfig().get(EsiaConfig.SIGNER_URL);
        boolean hasToken = existing != null && !blank(existing.getConfig().get(EsiaConfig.SIGNER_TOKEN));
        if (hasToken && signerToken.value() == null && !removeToken && tokenWouldMoveToAnotherHost(oldUrl, signerUrl.value())) {
            // Прежний токен предназначался прежнему хосту: молча отправить его на другой — значит отдать токен тому, кто задал адрес.
            return ExternalLoginResource.invalid("signerToken", "Адрес сервиса подписи сменился на другой хост: задайте токен для него заново или удалите прежний.");
        }

        // Сценарии входа нужны только новому провайдеру; нет их (проект создан не шаблоном) — ничего не создаётся.
        AuthenticationFlowModel first = existing == null ? realm.getFlowByAlias(ExternalLoginResource.FIRST_LOGIN_FLOW) : null;
        AuthenticationFlowModel after = existing == null ? realm.getFlowByAlias(ExternalLoginResource.AFTER_LOGIN_FLOW) : null;
        if (existing == null && (first == null || after == null)) {
            return ExternalLoginResource.notConfigured();
        }

        IdentityProviderModel model = existing != null ? new IdentityProviderModel(existing) : newProvider(first, after);
        Map<String, String> config = model.getConfig();
        boolean changed = existing == null;
        changed |= put(config, EsiaConfig.CLIENT_ID_KEY, clientId.value());
        changed |= put(config, EsiaConfig.SIGNER_URL, signerUrl.value());
        changed |= put(config, EsiaConfig.CERTIFICATE_HASH, certificateHash.value());
        changed |= put(config, ATTR_ENVIRONMENT, environment.value());
        if (environment.value() != null) {
            // Адреса среды пересчитываются, когда среду передали: окружение Keycloak (заглушка стенда) важнее выбранной среды — так решает оператор.
            EsiaRules.Urls urls = EsiaRules.urls(environment.value());
            put(config, "authorizationUrl", override("ESIA_AUTHORIZATION_URL", urls.authorization()));
            put(config, "tokenUrl", override("ESIA_TOKEN_URL", urls.token()));
            put(config, EsiaConfig.API_URL, override("ESIA_API_URL", urls.api()));
        }
        if (signerToken.value() != null) {
            config.put(EsiaConfig.SIGNER_TOKEN, signerToken.value());
            changed = true;
        } else if (removeToken && config.remove(EsiaConfig.SIGNER_TOKEN) != null) {
            changed = true;
        }
        if (changed) {
            // Проверяли другие значения (или другой токен): проверка устарела.
            config.remove(ATTR_CHECKED_AT);
            config.remove(ATTR_CHECKED_FOR);
        }

        boolean wasEnabled = existing != null && existing.isEnabled();
        boolean enabled = request.enabled == null ? wasEnabled : request.enabled;
        boolean skip = Boolean.TRUE.equals(request.skipCheck);
        boolean withoutCheck = false;
        if (enabled && (!wasEnabled || Boolean.TRUE.equals(request.enabled))) {
            if (blank(config.get(EsiaConfig.CLIENT_ID_KEY)) || blank(config.get(EsiaConfig.SIGNER_URL)) || blank(config.get(EsiaConfig.CERTIFICATE_HASH))) {
                return ExternalLoginResource.invalid("enabled", "Чтобы включить вход, задайте мнемонику, адрес сервиса подписи и хэш сертификата.");
            }
            // Проверка нужна, чтобы ВКЛЮЧИТЬ выключенный вход. Уже работающий не выключаем из-за правки (опечатку надо уметь поправить): проверка устареет, админка покажет «проверьте заново».
            if (!wasEnabled && !checkedFor(config)) {
                if (!skip) {
                    return ExternalLoginResource.invalid("enabled", "Сначала пройдите проверку подключения: включить вход без проверки нельзя.");
                }
                withoutCheck = true;
            }
        }
        model.setEnabled(enabled);

        try {
            if (existing == null) {
                session.identityProviders().create(model);
            } else {
                session.identityProviders().update(model);
            }
            LOG.log(withoutCheck ? Level.WARNING : Level.INFO, "Внешний вход " + ESIA + " в «" + realm.getName() + "»: " + (existing == null ? "создан" : "изменён")
                + ", хост сервиса подписи " + (signerUrl.value() != null ? "задан: " + host(signerUrl.value()) : "прежний") + ", токен " + (signerToken.value() != null ? "заменён" : removeToken ? "удалён" : "прежний")
                + ", " + (enabled ? "включён" : "выключен") + (withoutCheck ? " БЕЗ проверки подключения" : ""));
            return ok(realm, session.identityProviders().getByAlias(ESIA));
        } catch (ModelDuplicateException e) {
            session.getTransactionManager().setRollbackOnly();
            return Response.status(Response.Status.CONFLICT).entity(Map.of("error", "exists", "message",
                "Провайдер только что создан другим запросом: повторите.")).build();
        }
    }

    /**
     * Проверка подключения по сохранённым значениям; успех запоминается вместе с отпечатком проверенных значений. Сетевой вызов идёт внутри запроса (до {@link EsiaSignerCheck#DEADLINE}):
     * правка полей другим запросом за это время может быть потеряна (обновляется провайдер целиком), но «чужой» проверки у новых значений не будет — отпечаток не сойдётся.
     */
    Response check(RealmModel realm) {
        IdentityProviderModel existing = session.identityProviders().getByAlias(ESIA);
        if (existing == null || blank(existing.getConfig().get(EsiaConfig.SIGNER_URL)) || blank(existing.getConfig().get(EsiaConfig.CERTIFICATE_HASH))) {
            return ExternalLoginResource.invalid("signerUrl", "Сначала сохраните настройки: адрес сервиса подписи и хэш сертификата.");
        }
        String url = existing.getConfig().get(EsiaConfig.SIGNER_URL);
        // Политику адреса проверяем и здесь: правило могло ужесточиться, а значение быть сохранено раньше.
        AppRules.Checked<String> allowed = EsiaRules.signerEndpoint(url, EsiaRules.allowedHosts(System.getenv(ENV_ALLOWED_HOSTS)));
        EsiaSignerCheck.Result result = allowed.ok()
            ? EsiaSignerCheck.run(url, existing.getConfig().get(EsiaConfig.SIGNER_TOKEN), existing.getConfig().get(EsiaConfig.CERTIFICATE_HASH))
            : new EsiaSignerCheck.Result(List.of(EsiaSignerCheck.Step.failed("signer", allowed.message())));

        IdentityProviderModel model = new IdentityProviderModel(existing);
        String checkedAt = null;
        if (result.ok()) {
            checkedAt = Instant.now().toString();
            model.getConfig().put(ATTR_CHECKED_AT, checkedAt);
            model.getConfig().put(ATTR_CHECKED_FOR, fingerprint(model.getConfig()));
            session.identityProviders().update(model);
        } else if (model.getConfig().remove(ATTR_CHECKED_AT) != null | model.getConfig().remove(ATTR_CHECKED_FOR) != null) {
            session.identityProviders().update(model);
        }
        LOG.info("Внешний вход " + ESIA + " в «" + realm.getName() + "»: проверка подключения " + (result.ok() ? "пройдена" : "не пройдена"));

        List<Map<String, String>> steps = result.steps().stream()
            .map(step -> Map.of("id", step.id(), "status", step.status(), "message", step.message())).toList();
        Map<String, Object> body = new LinkedHashMap<>();
        body.put("ok", result.ok());
        body.put("steps", steps);
        body.put("checkedAt", checkedAt);
        return Response.ok(body).header("Cache-Control", "no-store").build();
    }

    private IdentityProviderModel newProvider(AuthenticationFlowModel first, AuthenticationFlowModel after) {
        IdentityProviderModel model = new IdentityProviderModel();
        model.setAlias(ESIA);
        model.setProviderId(ESIA);
        model.setDisplayName("Госуслуги");
        model.setTrustEmail(true);
        model.setStoreToken(false);
        model.setLinkOnly(false);
        model.setHideOnLogin(false);
        model.setEnabled(false);
        model.setFirstBrokerLoginFlowId(first.getId());
        model.setPostBrokerLoginFlowId(after.getId());
        Map<String, String> config = new LinkedHashMap<>();
        config.put("syncMode", "IMPORT");
        config.put("guiOrder", "1");
        model.setConfig(config);
        return model;
    }

    /** Состояние провайдера для экрана: токена сервиса подписи в ответе нет, только «задан»; проверка — только если она относится к текущим значениям. */
    private Response ok(RealmModel realm, IdentityProviderModel model) {
        Map<String, Object> body = new LinkedHashMap<>();
        Map<String, String> config = model == null ? Map.of() : model.getConfig();
        body.put("alias", ESIA);
        body.put("configured", model != null);
        body.put("enabled", model != null && model.isEnabled());
        body.put("clientId", model == null ? null : config.get(EsiaConfig.CLIENT_ID_KEY));
        body.put("signerUrl", config.get(EsiaConfig.SIGNER_URL));
        body.put("certificateHash", config.get(EsiaConfig.CERTIFICATE_HASH));
        body.put("environment", config.get(ATTR_ENVIRONMENT));
        body.put("signerTokenSet", !blank(config.get(EsiaConfig.SIGNER_TOKEN)));
        body.put("checkedAt", checkedFor(config) ? config.get(ATTR_CHECKED_AT) : null);
        URI base = session.getContext().getUri(UrlType.FRONTEND).getBaseUri();
        body.put("callbackUrl", Urls.identityProviderAuthnResponse(base, ESIA, realm.getName()).toString());
        return Response.ok(body).header("Cache-Control", "no-store").build();
    }

    /** Проверка относится к текущим значениям: отпечаток при проверке совпадает с отпечатком сейчас. */
    private static boolean checkedFor(Map<String, String> config) {
        String stored = config.get(ATTR_CHECKED_FOR);
        return !blank(config.get(ATTR_CHECKED_AT)) && stored != null && stored.equals(fingerprint(config));
    }

    /** Отпечаток значений, которые проверка подтверждает (токен — отдельно: его замена сбрасывает проверку явно, а хэшировать токен не нужно). */
    static String fingerprint(Map<String, String> config) {
        String text = String.join("\u0000", nullToEmpty(config.get(EsiaConfig.CLIENT_ID_KEY)), nullToEmpty(config.get(EsiaConfig.SIGNER_URL)),
            nullToEmpty(config.get(EsiaConfig.CERTIFICATE_HASH)), nullToEmpty(config.get(ATTR_ENVIRONMENT)));
        try {
            return HexFormat.of().formatHex(MessageDigest.getInstance("SHA-256").digest(text.getBytes(StandardCharsets.UTF_8)));
        } catch (NoSuchAlgorithmException e) {
            throw new IllegalStateException(e);
        }
    }

    /** Прежний токен предназначался прежнему хосту: при смене хоста его нельзя оставлять молча. */
    static boolean tokenWouldMoveToAnotherHost(String oldUrl, String newUrl) {
        return oldUrl != null && newUrl != null && !host(oldUrl).equals(host(newUrl));
    }

    private static String host(String url) {
        String host = URI.create(url).getHost();
        return host == null ? "" : host.toLowerCase(Locale.ROOT).replaceAll("\\.+$", "");
    }

    /** Значение окружения Keycloak (заглушка стенда) важнее адресов среды: так решает оператор, а не админ проекта. */
    private static String override(String name, String fallback) {
        String value = System.getenv(name);
        return value == null || value.isBlank() ? fallback : value.trim();
    }

    /** Записывает значение, если оно задано; true — если что-то изменилось. */
    private static boolean put(Map<String, String> config, String key, String value) {
        if (value == null) {
            return false;
        }
        String old = config.put(key, value);
        return !value.equals(old);
    }

    private static String nullToEmpty(String value) {
        return value == null ? "" : value;
    }

    private static boolean blank(String value) {
        return value == null || value.isBlank();
    }
}
