package platform.keycloak.auth;

import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Objects;
import java.util.stream.Collectors;

import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.NotAuthorizedException;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.PUT;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.Response;

import org.keycloak.authorization.AuthorizationProvider;
import org.keycloak.authorization.fgap.AdminPermissionsSchema;
import org.keycloak.authorization.model.Policy;
import org.keycloak.authorization.model.Resource;
import org.keycloak.authorization.model.ResourceServer;
import org.keycloak.models.ClientModel;
import org.keycloak.models.ClientScopeModel;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.ModelDuplicateException;
import org.keycloak.models.ProtocolMapperModel;
import org.keycloak.models.RealmModel;
import org.keycloak.models.RoleModel;
import org.keycloak.protocol.oidc.OIDCLoginProtocol;
import org.keycloak.services.managers.AppAuthManager;
import org.keycloak.services.managers.AuthenticationManager.AuthResult;
import org.keycloak.services.resource.RealmResourceProvider;

/**
 * /realms/{realm}/platform-apps — приложения проекта из админки (платформа 16.1.2, ADR 0036). То же, что делает scripts/project/add-app.py, но изнутри Keycloak и по узкой роли:
 * GET apps — приложения проекта (клиент с областью токена {app}-contract) с адресами возврата и ролью по умолчанию;
 * POST apps {code, name, defaultRole?, webUrls?} — создать приложение: клиент (носитель ролей), роль access-denied, роль по умолчанию (она есть у всех людей проекта), область токена,
 * право сервиса входа на клиент (FGAP v2) и, если указаны адреса, клиент входа {code}-web (браузер, PKCE);
 * PUT apps/{code}/web {webUrls} — сменить адреса возврата (клиент входа создаётся, если его не было).
 * Только с токеном учётки с ролью realm manage-apps (служебная учётка сервиса входа). Все данные проверяет {@link AppRules} здесь, а не только в сервисе. Любой сбой посередине откатывает
 * всё сделанное: исключение уходит наружу, транзакция запроса отменяется.
 */
public final class AppsResource implements RealmResourceProvider {

    /** Разрешение FGAP v2, куда входят клиенты приложений (создаёт add-app.py и шаблон realm): сервис входа через него управляет ролями и правами приложений. */
    static final String FGAP_PERMISSION = "Клиенты приложений с ролями: view, map-roles, manage, map-roles-composite";

    private static final String OPENID_MIN_SCOPE = "openid-min";

    private final KeycloakSession session;

    public AppsResource(KeycloakSession session) {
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
    @Path("apps")
    @Produces(MediaType.APPLICATION_JSON)
    public Response list() {
        RealmModel realm = session.getContext().getRealm();
        Response denied = checkManager(realm);
        if (denied != null) {
            return denied;
        }
        List<Map<String, Object>> apps = realm.getClientsStream()
            .filter(client -> realm.getClientScopesStream().anyMatch(scope -> scope.getName().equals(AppRules.contractScope(client.getClientId()))))
            .sorted((a, b) -> a.getClientId().compareTo(b.getClientId()))
            .map(client -> view(realm, client))
            .collect(Collectors.toList());
        return Response.ok(apps).header("Cache-Control", "no-store").build();
    }

    @POST
    @Path("apps")
    @Consumes(MediaType.APPLICATION_JSON)
    @Produces(MediaType.APPLICATION_JSON)
    public Response create(CreateRequest request) {
        RealmModel realm = session.getContext().getRealm();
        Response denied = checkManager(realm);
        if (denied != null) {
            return denied;
        }
        if (request == null) {
            return invalid("code", "Тело запроса обязательно.");
        }
        AppRules.Checked<String> code = AppRules.code(request.code);
        AppRules.Checked<String> name = AppRules.name(request.name);
        AppRules.Checked<String> role = AppRules.defaultRole(request.defaultRole);
        AppRules.Checked<List<String>> urls = AppRules.webUrls(request.webUrls);
        for (AppRules.Checked<?> checked : List.of(code, name, role, urls)) {
            if (!checked.ok()) {
                return invalid(checked.field(), checked.message());
            }
        }
        String app = code.value();
        if (realm.getClientByClientId(app) != null || realm.getClientByClientId(AppRules.webClient(app)) != null
            || realm.getClientScopesStream().anyMatch(scope -> scope.getName().equals(AppRules.contractScope(app)))) {
            return Response.status(Response.Status.CONFLICT).entity(Map.of("error", "exists", "field", "code",
                "message", "Приложение или клиент с таким кодом уже есть.")).build();
        }

        try {
            ClientModel client = createClient(realm, app, name.value());
            RoleModel defaultRole = createRoles(realm, client, app, role.value());
            ClientScopeModel scope = createContractScope(realm, app, name.value());
            wireServicePermission(realm, client);
            if (!urls.value().isEmpty()) {
                createWebClient(realm, app, name.value(), scope, urls.value());
            }
            Map<String, Object> body = view(realm, client);
            body.put("defaultRole", defaultRole == null ? null : defaultRole.getName());
            return Response.status(Response.Status.CREATED).entity(body).header("Cache-Control", "no-store").build();
        } catch (ModelDuplicateException e) {
            // Два запроса с одним кодом одновременно: второй упёрся в уникальность. Транзакция второго отменяется.
            session.getTransactionManager().setRollbackOnly();
            return Response.status(Response.Status.CONFLICT).entity(Map.of("error", "exists", "field", "code",
                "message", "Приложение или клиент с таким кодом уже есть.")).build();
        } catch (IllegalStateException e) {
            // Realm создан не шаблоном проекта (нет точечных прав или разрешения для приложений): сервис покажет причину; всё созданное откатывается.
            session.getTransactionManager().setRollbackOnly();
            return Response.status(Response.Status.INTERNAL_SERVER_ERROR).entity(Map.of("error", "not_configured", "message", e.getMessage())).build();
        }
    }

    @PUT
    @Path("apps/{code}/web")
    @Consumes(MediaType.APPLICATION_JSON)
    @Produces(MediaType.APPLICATION_JSON)
    public Response updateWeb(@PathParam("code") String code, WebRequest request) {
        RealmModel realm = session.getContext().getRealm();
        Response denied = checkManager(realm);
        if (denied != null) {
            return denied;
        }
        ClientModel client = AppRules.code(code).ok() ? realm.getClientByClientId(code) : null;
        ClientScopeModel scope = client == null ? null : realm.getClientScopesStream()
            .filter(candidate -> candidate.getName().equals(AppRules.contractScope(code))).findFirst().orElse(null);
        if (scope == null) {
            return Response.status(Response.Status.NOT_FOUND).entity(Map.of("error", "not_found")).build();
        }
        AppRules.Checked<List<String>> urls = AppRules.webUrls(request == null ? null : request.webUrls);
        if (!urls.ok()) {
            return invalid(urls.field(), urls.message());
        }
        if (urls.value().isEmpty()) {
            return invalid("webUrls", "Нужен хотя бы один адрес возврата.");
        }
        ClientModel web = realm.getClientByClientId(AppRules.webClient(code));
        if (web == null) {
            try {
                createWebClient(realm, code, client.getName() == null ? code : client.getName(), scope, urls.value());
            } catch (ModelDuplicateException e) {
                // Два запроса одновременно: клиент входа уже создал другой. Транзакция этого отменяется.
                session.getTransactionManager().setRollbackOnly();
                return Response.status(Response.Status.CONFLICT).entity(Map.of("error", "exists", "field", "webUrls",
                    "message", "Клиент входа приложения только что создан другим запросом: повторите.")).build();
            }
        } else {
            applyWebUrls(web, urls.value());
        }
        return Response.ok(view(realm, client)).header("Cache-Control", "no-store").build();
    }

    // ───────────────────────────── создание ─────────────────────────────

    private ClientModel createClient(RealmModel realm, String app, String name) {
        ClientModel client = realm.addClient(app);
        client.setName(name);
        client.setEnabled(true);
        client.setProtocol(OIDCLoginProtocol.LOGIN_PROTOCOL);
        client.setBearerOnly(true);
        client.setPublicClient(false);
        client.setStandardFlowEnabled(false);
        client.setDirectAccessGrantsEnabled(false);
        client.setDescription("Приложение «" + name + "»: носитель ролей и audience");
        return client;
    }

    /** access-denied — админ закрывает доступ; роль по умолчанию — у всех людей проекта (входит в default-roles realm). Возвращает роль по умолчанию или null. */
    private RoleModel createRoles(RealmModel realm, ClientModel client, String app, String defaultRoleName) {
        RoleModel denied = client.addRole(AppRules.ACCESS_DENIED_ROLE);
        denied.setDescription("Доступ к «" + client.getName() + "» закрыт");
        if (defaultRoleName == null) {
            return null;
        }
        RoleModel role = client.addRole(defaultRoleName);
        role.setDescription(defaultRoleName);
        role.setSingleAttribute("kind", "role");
        role.setSingleAttribute("builtin", "true");
        realm.getDefaultRole().addCompositeRole(role);
        return role;
    }

    private ClientScopeModel createContractScope(RealmModel realm, String app, String name) {
        ClientScopeModel scope = realm.addClientScope(AppRules.contractScope(app));
        scope.setProtocol(OIDCLoginProtocol.LOGIN_PROTOCOL);
        scope.setDescription(AppRules.contractDescription(name));
        scope.setAttribute("include.in.token.scope", "false");
        scope.setAttribute("display.on.consent.screen", "false");
        for (AppRules.MapperSpec spec : AppRules.contractMappers(app)) {
            ProtocolMapperModel mapper = new ProtocolMapperModel();
            mapper.setName(spec.name());
            mapper.setProtocol(OIDCLoginProtocol.LOGIN_PROTOCOL);
            mapper.setProtocolMapper(spec.type());
            mapper.setConfig(new LinkedHashMap<>(spec.config()));
            scope.addProtocolMapper(mapper);
        }
        return scope;
    }

    /** Клиент — в разрешение FGAP v2 сервиса входа: так админка управляет его ролями и правами. Как делает Keycloak, когда в разрешение добавляют клиента через Admin API. */
    private void wireServicePermission(RealmModel realm, ClientModel client) {
        ClientModel permissionsClient = realm.getAdminPermissionsClient();
        if (permissionsClient == null) {
            throw new IllegalStateException("В realm не включены точечные права администрирования (admin-permissions).");
        }
        AuthorizationProvider authorization = session.getProvider(AuthorizationProvider.class);
        ResourceServer server = authorization.getStoreFactory().getResourceServerStore().findByClient(permissionsClient);
        Policy permission = server == null ? null : authorization.getStoreFactory().getPolicyStore().findByName(server, FGAP_PERMISSION);
        if (permission == null) {
            throw new IllegalStateException("В realm нет разрешения «" + FGAP_PERMISSION + "»: realm создан не шаблоном проекта?");
        }
        Resource resource = AdminPermissionsSchema.SCHEMA.getOrCreateResource(
            session, server, permission.getType(), permission.getResourceType(), client.getId());
        permission.addResource(Objects.requireNonNull(resource, "ресурс клиента в admin-permissions"));
    }

    private ClientModel createWebClient(RealmModel realm, String app, String name, ClientScopeModel contract, List<String> origins) {
        ClientModel web = realm.addClient(AppRules.webClient(app));
        web.setName(name + ": вход");
        web.setEnabled(true);
        web.setProtocol(OIDCLoginProtocol.LOGIN_PROTOCOL);
        web.setPublicClient(true);
        web.setStandardFlowEnabled(true);
        web.setDirectAccessGrantsEnabled(false);
        web.setAttribute("pkce.code.challenge.method", "S256");
        web.setAttribute("platform.app", app);
        applyWebUrls(web, origins);
        web.addClientScope(contract, true);
        realm.getClientScopesStream().filter(scope -> scope.getName().equals(OPENID_MIN_SCOPE)).findFirst().ifPresent(scope -> web.addClientScope(scope, true));
        return web;
    }

    private void applyWebUrls(ClientModel web, List<String> origins) {
        web.setRedirectUris(new java.util.HashSet<>(origins.stream().map(origin -> origin + "/*").collect(Collectors.toList())));
        web.setWebOrigins(new java.util.HashSet<>(origins));
        web.setAttribute("post.logout.redirect.uris", String.join("##", origins.stream().map(origin -> origin + "/*").collect(Collectors.toList())));
    }

    // ───────────────────────────── ответ и доступ ─────────────────────────────

    private Map<String, Object> view(RealmModel realm, ClientModel client) {
        Map<String, Object> body = new LinkedHashMap<>();
        body.put("code", client.getClientId());
        body.put("name", client.getName());
        ClientModel web = realm.getClientByClientId(AppRules.webClient(client.getClientId()));
        List<String> urls = new ArrayList<>();
        if (web != null && web.getRedirectUris() != null) {
            // Адреса возврата как есть (без «/*» на конце): у приложения, заведённого скриптом, в них могут быть пути — админ их видит и не теряет молча.
            urls.addAll(web.getRedirectUris().stream().map(uri -> uri.endsWith("/*") ? uri.substring(0, uri.length() - 2) : uri)
                .distinct().sorted().collect(Collectors.toList()));
        }
        body.put("webUrls", urls);
        String defaultRole = null;
        RoleModel base = realm.getDefaultRole();
        if (base != null) {
            defaultRole = base.getCompositesStream()
                .filter(role -> role.isClientRole() && client.getId().equals(role.getContainerId()))
                .map(RoleModel::getName).sorted().findFirst().orElse(null);
        }
        body.put("defaultRole", defaultRole);
        return body;
    }

    private static Response invalid(String field, String message) {
        return Response.status(Response.Status.BAD_REQUEST).entity(Map.of("error", "invalid", "field", String.valueOf(field), "message", message)).build();
    }

    /** null — можно; иначе ответ с отказом (как у остальных настроек платформы: токен учётки с нужной ролью realm). */
    private Response checkManager(RealmModel realm) {
        AuthResult auth;
        try {
            auth = new AppAuthManager.BearerTokenAuthenticator(session).authenticate();
        } catch (NotAuthorizedException e) {
            auth = null;
        }
        if (auth == null || auth.getUser() == null) {
            return Response.status(Response.Status.UNAUTHORIZED).build();
        }
        RoleModel role = realm.getRole(AppRules.MANAGE_ROLE);
        if (role == null || !auth.getUser().hasRole(role)) {
            return Response.status(Response.Status.FORBIDDEN).build();
        }
        return null;
    }

    /** Тело POST apps. */
    public static final class CreateRequest {
        public String code;
        public String name;
        public String defaultRole;
        public List<String> webUrls;
    }

    /** Тело PUT apps/{code}/web. */
    public static final class WebRequest {
        public List<String> webUrls;
    }
}
