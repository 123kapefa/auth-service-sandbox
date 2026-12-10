package platform.keycloak.auth;

import java.net.URI;
import java.time.Instant;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.logging.Logger;

import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.PUT;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.Response;

import org.keycloak.models.AuthenticationFlowModel;
import org.keycloak.models.IdentityProviderModel;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.ModelDuplicateException;
import org.keycloak.models.RealmModel;
import org.keycloak.services.Urls;
import org.keycloak.services.resource.RealmResourceProvider;
import org.keycloak.urls.UrlType;

/**
 * /realms/{realm}/platform-external-login — вход через внешних провайдеров из админки (платформа 18.1, ADR 0037). То же, что делает scripts/project/enable-external-login.py, но изнутри
 * Keycloak и по узкой роли:
 * GET providers/{alias} — состояние: настроен ли, включён ли, Client ID, задан ли секрет (последние знаки и дата смены), адрес возврата для кабинета провайдера;
 * PUT providers/{alias} {clientId?, clientSecret?, enabled?} — создать провайдера или изменить: секрет только на запись (пусто — прежний остаётся), включить и выключить.
 * Пока поддерживается yandex. Только с токеном учётки с ролью realm manage-external-login (служебная учётка сервиса входа). Данные проверяет {@link ExternalLoginRules} здесь, а не
 * только в сервисе. Секрет не попадает ни в один ответ и ни в одну запись журнала; любой сбой посередине откатывает сделанное вместе с транзакцией запроса.
 */
public final class ExternalLoginResource implements RealmResourceProvider {

    static final String YANDEX = "yandex";
    /** Сценарии входа из шаблона realm (их создаёт new-project.py или миграция настроек): новый человек и привязка к существующему. */
    static final String FIRST_LOGIN_FLOW = "platform first external login";
    static final String AFTER_LOGIN_FLOW = "platform after external login";

    private static final Logger LOG = Logger.getLogger(ExternalLoginResource.class.getName());

    private static final String ATTR_SECRET_HINT = "platform.secretHint";
    private static final String ATTR_UPDATED_AT = "platform.updatedAt";

    private final KeycloakSession session;

    public ExternalLoginResource(KeycloakSession session) {
        this.session = session;
    }

    @Override
    public Object getResource() {
        return this;
    }

    @Override
    public void close() {
    }

    @GET
    @Path("providers/{alias}")
    @Produces(MediaType.APPLICATION_JSON)
    public Response get(@PathParam("alias") String alias) {
        RealmModel realm = session.getContext().getRealm();
        Response denied = ManagerAccess.check(session, realm, ExternalLoginRules.MANAGE_ROLE);
        if (denied != null) {
            return denied;
        }
        if (EsiaSettings.ESIA.equals(alias)) {
            return new EsiaSettings(session).get(realm);
        }
        if (!YANDEX.equals(alias)) {
            return notFound();
        }
        return ok(realm, session.identityProviders().getByAlias(alias));
    }

    /** Госуслуги (18.2): настройки провайдера esia. Путь «providers/esia» важнее шаблона «providers/{alias}». */
    @PUT
    @Path("providers/esia")
    @Consumes(MediaType.APPLICATION_JSON)
    @Produces(MediaType.APPLICATION_JSON)
    public Response putEsia(EsiaSettings.SaveRequest request) {
        RealmModel realm = session.getContext().getRealm();
        Response denied = ManagerAccess.check(session, realm, ExternalLoginRules.MANAGE_ROLE);
        return denied != null ? denied : new EsiaSettings(session).put(realm, request);
    }

    /** Проверка подключения Госуслуг по сохранённым значениям: сервис подписи, подпись, хэш сертификата. */
    @POST
    @Path("providers/esia/check")
    @Produces(MediaType.APPLICATION_JSON)
    public Response checkEsia() {
        RealmModel realm = session.getContext().getRealm();
        Response denied = ManagerAccess.check(session, realm, ExternalLoginRules.MANAGE_ROLE);
        return denied != null ? denied : new EsiaSettings(session).check(realm);
    }

    @PUT
    @Path("providers/{alias}")
    @Consumes(MediaType.APPLICATION_JSON)
    @Produces(MediaType.APPLICATION_JSON)
    public Response put(@PathParam("alias") String alias, SaveRequest request) {
        RealmModel realm = session.getContext().getRealm();
        Response denied = ManagerAccess.check(session, realm, ExternalLoginRules.MANAGE_ROLE);
        if (denied != null) {
            return denied;
        }
        if (!YANDEX.equals(alias)) {
            return notFound();
        }
        if (request == null) {
            return invalid("clientId", "Тело запроса обязательно.");
        }
        IdentityProviderModel existing = session.identityProviders().getByAlias(alias);

        // Пустое поле — «не менять»: у существующего провайдера остаётся прежнее; при создании нужны оба.
        String idValue = ExternalLoginRules.blankToNull(request.clientId);
        String secretValue = ExternalLoginRules.blankToNull(request.clientSecret);
        AppRules.Checked<String> clientId = idValue == null && existing != null
            ? AppRules.Checked.of(null) : ExternalLoginRules.clientId(idValue);
        AppRules.Checked<String> secret = secretValue == null && existing != null
            ? AppRules.Checked.of(null) : ExternalLoginRules.clientSecret(secretValue);
        for (AppRules.Checked<?> checked : List.of(clientId, secret)) {
            if (!checked.ok()) {
                return invalid(checked.field(), checked.message());
            }
        }
        boolean enabled = request.enabled == null ? (existing == null || existing.isEnabled()) : request.enabled;
        boolean hasSecret = secret.value() != null || (existing != null && existing.getConfig().get("clientSecret") != null);
        boolean hasClientId = clientId.value() != null || (existing != null && existing.getConfig().get("clientId") != null);
        if (enabled && !hasSecret) {
            return invalid("clientSecret", "Чтобы включить вход, задайте секрет.");
        }
        if (enabled && !hasClientId) {
            return invalid("clientId", "Чтобы включить вход, задайте Client ID.");
        }

        // Сценарии входа нужны только новому провайдеру; нет их (проект создан не шаблоном) — ничего не создаётся.
        AuthenticationFlowModel first = existing == null ? realm.getFlowByAlias(FIRST_LOGIN_FLOW) : null;
        AuthenticationFlowModel after = existing == null ? realm.getFlowByAlias(AFTER_LOGIN_FLOW) : null;
        if (existing == null && (first == null || after == null)) {
            return notConfigured();
        }

        try {
            // Правим копию, а не объект из кэша Keycloak: он общий для запросов, и неоткатное изменение на месте увидели бы чужие.
            IdentityProviderModel model = existing != null ? new IdentityProviderModel(existing) : newProvider(first, after);
            apply(model, clientId.value(), secret.value(), enabled);
            // Через хранилище провайдеров, как Admin API: оно сообщает кэшам об изменении. Устаревшие realm.addIdentityProvider/updateIdentityProvider этого не делают,
            // и после правки провайдера Keycloak перестаёт находить привязки людей (вход снова просит «привязать аккаунт»).
            if (existing == null) {
                session.identityProviders().create(model);
            } else {
                session.identityProviders().update(model);
            }
            // В журнал Keycloak — что изменено, без значений (кто — в журнале сервиса входа, он вызывает плагин).
            LOG.info("Внешний вход " + YANDEX + " в «" + realm.getName() + "»: " + (existing == null ? "создан" : "изменён")
                + ", секрет " + (secret.value() == null ? "прежний" : "заменён") + ", " + (enabled ? "включён" : "выключен"));
            return ok(realm, session.identityProviders().getByAlias(alias));
        } catch (ModelDuplicateException e) {
            // Два запроса одновременно: провайдера уже создал другой. Транзакция этого отменяется.
            session.getTransactionManager().setRollbackOnly();
            return Response.status(Response.Status.CONFLICT).entity(Map.of("error", "exists", "message",
                "Провайдер только что создан другим запросом: повторите.")).build();
        }
    }

    // ───────────────────────────── изменение ─────────────────────────────

    /** Голая модель, как создаёт Admin API (скрипт делает то же): настройки по умолчанию и проверку полей даёт сам провайдер при входе. */
    private IdentityProviderModel newProvider(AuthenticationFlowModel first, AuthenticationFlowModel after) {
        IdentityProviderModel model = new IdentityProviderModel();
        model.setAlias(YANDEX);
        model.setProviderId(YANDEX);
        model.setDisplayName("Яндекс ID");
        model.setTrustEmail(true);
        model.setStoreToken(false);
        model.setLinkOnly(false);
        model.setHideOnLogin(false);
        model.setFirstBrokerLoginFlowId(first.getId());
        model.setPostBrokerLoginFlowId(after.getId());
        Map<String, String> config = new LinkedHashMap<>();
        config.put("syncMode", "IMPORT");
        config.put("guiOrder", "2");
        config.put("clientAuthMethod", "client_secret_post");
        // Адреса провайдера задаёт только оператор (окружение Keycloak: заглушка стенда); из админки их не поменять. Не заданы — настоящие (задаёт сам плагин провайдера).
        putIfPresent(config, "authorizationUrl", System.getenv("YANDEX_AUTHORIZATION_URL"));
        putIfPresent(config, "tokenUrl", System.getenv("YANDEX_TOKEN_URL"));
        putIfPresent(config, "userInfoUrl", System.getenv("YANDEX_USER_INFO_URL"));
        model.setConfig(config);
        return model;
    }

    private static void putIfPresent(Map<String, String> config, String key, String value) {
        if (value != null && !value.isBlank()) {
            config.put(key, value);
        }
    }

    private static void apply(IdentityProviderModel model, String clientId, String secret, boolean enabled) {
        Map<String, String> config = model.getConfig();
        if (clientId != null) {
            config.put("clientId", clientId);
        }
        if (secret != null) {
            config.put("clientSecret", secret);
            config.put(ATTR_SECRET_HINT, ExternalLoginRules.secretHint(secret));
            config.put(ATTR_UPDATED_AT, Instant.now().toString());
        }
        model.setEnabled(enabled);
    }

    // ───────────────────────────── ответ ─────────────────────────────

    /** Состояние провайдера для экрана. Секрета здесь нет и быть не может: только «задан», последние знаки и дата. */
    private Response ok(RealmModel realm, IdentityProviderModel model) {
        Map<String, Object> body = new LinkedHashMap<>();
        body.put("alias", YANDEX);
        body.put("configured", model != null);
        body.put("enabled", model != null && model.isEnabled());
        body.put("clientId", model == null ? null : model.getConfig().get("clientId"));
        String secret = model == null ? null : model.getConfig().get("clientSecret");
        // Подсказка и дата — только если относятся к нынешнему секрету (его могли сменить скриптом или консолью Keycloak).
        String hint = ExternalLoginRules.currentHint(secret, model == null ? null : model.getConfig().get(ATTR_SECRET_HINT));
        body.put("secretSet", secret != null);
        body.put("secretHint", hint);
        body.put("secretUpdatedAt", hint == null ? null : model.getConfig().get(ATTR_UPDATED_AT));
        body.put("callbackUrl", callbackUrl(realm));
        return Response.ok(body).header("Cache-Control", "no-store").build();
    }

    /** Адрес возврата для кабинета Яндекса — по публичному адресу Keycloak (не по внутреннему, с которого пришёл запрос сервиса). */
    private String callbackUrl(RealmModel realm) {
        URI base = session.getContext().getUri(UrlType.FRONTEND).getBaseUri();
        return Urls.identityProviderAuthnResponse(base, YANDEX, realm.getName()).toString();
    }

    /** В проекте нет сценариев внешнего входа: ничего не создаётся (общий ответ для Яндекса и Госуслуг). */
    static Response notConfigured() {
        return Response.status(Response.Status.INTERNAL_SERVER_ERROR).entity(Map.of("error", "not_configured", "message",
            "В проекте нет сценариев внешнего входа («" + FIRST_LOGIN_FLOW + "», «" + AFTER_LOGIN_FLOW + "»): проект создан не шаблоном? См. scripts/project/enable-external-login.py.")).build();
    }

    private static Response notFound() {
        return Response.status(Response.Status.NOT_FOUND).entity(Map.of("error", "not_found")).build();
    }

    static Response invalid(String field, String message) {
        return Response.status(Response.Status.BAD_REQUEST).entity(Map.of("error", "invalid", "field", String.valueOf(field), "message", message)).build();
    }

    /** Тело PUT providers/{alias}. Все поля необязательны при изменении; при создании нужны clientId и clientSecret. */
    public static final class SaveRequest {
        public String clientId;
        public String clientSecret;
        public Boolean enabled;
    }
}
