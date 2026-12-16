package platform.keycloak.auth;

import java.util.ArrayList;
import java.util.List;
import java.util.Map;

import org.keycloak.credential.CredentialModel;
import org.keycloak.models.ClientModel;
import org.keycloak.models.ClientSessionContext;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.ProtocolMapperModel;
import org.keycloak.models.UserModel;
import org.keycloak.models.UserSessionModel;
import org.keycloak.protocol.oidc.mappers.AbstractOIDCProtocolMapper;
import org.keycloak.protocol.oidc.mappers.OIDCAccessTokenMapper;
import org.keycloak.protocol.oidc.mappers.OIDCAttributeMapperHelper;
import org.keycloak.protocol.oidc.mappers.TokenIntrospectionTokenMapper;
import org.keycloak.protocol.oidc.mappers.UserInfoTokenMapper;
import org.keycloak.provider.ProviderConfigProperty;
import org.keycloak.representations.IDToken;

/**
 * Роли и права приложения в токене. role и available_roles — только роли (режимы) клиента приложения, без прав
 * (стандартный маппер ролей клиента положил бы и права: роли составные). permissions — права активного режима:
 * админ в режиме покупателя получает права покупателя. Сервисы читают права из токена — карта в их коде не нужна.
 * Режим ещё не выбран (атрибута нет) — роль приложения из ролей по умолчанию realm: она же в active_mode.
 * access_version и mode_version — версии доступа пользователя и роли активного режима: по ним сервисы узнают, что
 * доступ изменился, и просят клиента обновить токен (умный рефреш).
 * Токен служебной учётки (сервис проекта по ключу) — без ролей пользователя (у сервиса нет режимов, роли по умолчанию
 * realm ему не нужны), permissions — выданные сервису права в этом приложении, client_id — какой сервис: по нему
 * сервисы отличают сервис от человека. Права сервиса в других приложениях проекта (orders → notifications.send) —
 * в app_permissions по приложениям, а сами приложения — в aud: токен по ключу адресован только тем сервисам, куда
 * сервису можно, и каждый видит только свои права.
 * step_up (17.5) — объект «право → уровень подтверждения» только для прав активного режима с уровнем recent или
 * second-factor (максимум из объявленного кодом и выставленного админом); mfa_at — когда человек последний раз
 * подтвердил себя вторым фактором (секунды Unix; нет — фактора в сессии не было). Токен ключа сервиса их не получает.
 */
public final class AppRolesMapper extends AbstractOIDCProtocolMapper
    implements OIDCAccessTokenMapper, UserInfoTokenMapper, TokenIntrospectionTokenMapper {

    public static final String PROVIDER_ID = "platform-app-roles";
    public static final String ROLES_CLIENT = "roles.client";
    public static final String MODE_ATTRIBUTE = "mode.attribute";
    private static final String DEFAULT_MODE_ATTRIBUTE = "active_mode";
    static final String ACCESS_VERSION = "access_version";
    static final String MODE_VERSION = "mode_version";
    static final String SERVICE_CLIENT = "client_id";
    static final String ACTIVE_MODE = "active_mode";
    static final String APP_PERMISSIONS = "app_permissions";
    static final String STEP_UP = "step_up";
    static final String MFA_AT = "mfa_at";
    /** Claim «у человека есть второй фактор» (только в токене входа сотрудников, см. {@link #SECOND_FACTOR_FLAG}). */
    static final String SECOND_FACTOR = AdminSecondFactorRules.STAFF_FACTOR_NOTE;
    /** Настройка маппера: класть claim {@link #SECOND_FACTOR}. Её ставит link-staff.py только на клиенте проекта в realm staff. */
    public static final String SECOND_FACTOR_FLAG = "second.factor.claim";

    private static final List<ProviderConfigProperty> CONFIG = new ArrayList<>();

    static {
        ProviderConfigProperty client = new ProviderConfigProperty();
        client.setName(ROLES_CLIENT);
        client.setLabel("Клиент приложения");
        client.setHelpText("Клиент, роли которого — роли и права приложения (например, auth-api).");
        client.setType(ProviderConfigProperty.CLIENT_LIST_TYPE);
        CONFIG.add(client);
        ProviderConfigProperty mode = new ProviderConfigProperty();
        mode.setName(MODE_ATTRIBUTE);
        mode.setLabel("Атрибут активного режима");
        mode.setHelpText("Атрибут пользователя с активным режимом в этом приложении (по умолчанию active_mode).");
        mode.setType(ProviderConfigProperty.STRING_TYPE);
        mode.setDefaultValue(DEFAULT_MODE_ATTRIBUTE);
        CONFIG.add(mode);
        ProviderConfigProperty secondFactor = new ProviderConfigProperty();
        secondFactor.setName(SECOND_FACTOR_FLAG);
        secondFactor.setLabel("Отметка второго фактора");
        secondFactor.setHelpText("Класть claim second_factor, если у человека есть приложение-аутентификатор или ключ доступа. Включается только на клиенте проекта в realm входа сотрудников.");
        secondFactor.setType(ProviderConfigProperty.BOOLEAN_TYPE);
        secondFactor.setDefaultValue("false");
        CONFIG.add(secondFactor);
        OIDCAttributeMapperHelper.addIncludeInTokensConfig(CONFIG, AppRolesMapper.class);
    }

    @Override
    public String getId() {
        return PROVIDER_ID;
    }

    @Override
    public String getDisplayType() {
        return "Sandbox: роли приложения";
    }

    @Override
    public String getDisplayCategory() {
        return TOKEN_MAPPER_CATEGORY;
    }

    @Override
    public String getHelpText() {
        return "role и available_roles — роли (режимы) приложения без прав; permissions — права активного режима.";
    }

    @Override
    public List<ProviderConfigProperty> getConfigProperties() {
        return CONFIG;
    }

    @Override
    protected void setClaim(IDToken token, ProtocolMapperModel mapping, UserSessionModel userSession,
        KeycloakSession session, ClientSessionContext clientSession) {
        ClientModel client = session.getContext().getRealm().getClientByClientId(mapping.getConfig().get(ROLES_CLIENT));
        if (client == null) {
            return;
        }

        UserModel user = userSession.getUser();
        if (user.getServiceAccountClientLink() != null) {
            ClientModel service = session.getContext().getRealm().getClientById(user.getServiceAccountClientLink());
            keepServiceRole(token.getOtherClaims());
            token.getOtherClaims().put("available_roles", List.of());
            token.getOtherClaims().put("permissions", AppRoles.servicePermissionsOf(client, user));
            token.getOtherClaims().put(SERVICE_CLIENT, service == null ? user.getServiceAccountClientLink() : service.getClientId());
            Map<String, List<String>> apps = AppRoles.serviceAppPermissionsOf(client, user);
            if (!apps.isEmpty()) {
                token.getOtherClaims().put(APP_PERMISSIONS, apps);
                apps.keySet().forEach(token::addAudience);
            }
            return;
        }

        List<String> roles = AppRoles.rolesOf(client, user);
        String modeAttribute = mapping.getConfig().getOrDefault(MODE_ATTRIBUTE, DEFAULT_MODE_ATTRIBUTE);
        token.getOtherClaims().put("role", roles);
        token.getOtherClaims().put("available_roles", roles);
        String activeMode = user.getFirstAttribute(modeAttribute);
        if (activeMode == null) {
            // Режим в приложении ещё не выбирали (новый пользователь, приложение подключили позже) — роль по умолчанию.
            activeMode = AppRoles.defaultModeOf(client, user);
            if (activeMode != null) {
                token.getOtherClaims().put(ACTIVE_MODE, activeMode);
            }
        }
        List<String> permissions = AppRoles.permissionsOf(client, user, activeMode);
        if (StaffOnlyRules.enabled(session.getContext().getRealm()::getAttribute)
            && !StaffOnlyRules.viaStaff(userSession.getBrokerUserId(), staffLinkUserId(session, user))) {
            // Проект со входом сотрудников (19.5, 19.9): права области админки — только в сессии, начатой через вход сотрудников. Обычный аккаунт проекта их не получает,
            // какая бы роль ему ни была выдана, а рабочий аккаунт, вошедший в проект своим паролем на публичной странице (подбор пароля), — тоже.
            permissions = StaffOnlyRules.withoutAdminArea(permissions);
        }
        token.getOtherClaims().put("permissions", permissions);
        // Step-up (17.5): уровень подтверждения прав с защитой и время последнего второго фактора — сервис проверяет без похода в каталог.
        Map<String, String> stepUp = AppRoles.stepUpOf(client, permissions);
        if (!stepUp.isEmpty()) {
            token.getOtherClaims().put(STEP_UP, stepUp);
        }
        long mfaAt = SecondFactorAt.lastAt(session.getContext().getRealm(), userSession);
        if (mfaAt > 0) {
            token.getOtherClaims().put(MFA_AT, mfaAt);
        }
        // Вход сотрудников (20.1): второй фактор там обязателен, и вход без него не завершается (код из приложения или первая настройка в этом же входе). Проекту нужна не метка времени
        // (первая настройка её не ставит, иначе украденная сессия без фактора получила бы подтверждение), а факт «фактор есть».
        if (Boolean.parseBoolean(mapping.getConfig().get(SECOND_FACTOR_FLAG))
            && AdminSecondFactorRules.hasSecondFactorCredential(user.credentialManager().getStoredCredentialsStream().map(CredentialModel::getType).toList())) {
            token.getOtherClaims().put(SECOND_FACTOR, "true");
        }
        putVersion(token, ACCESS_VERSION, user.getFirstAttribute(ACCESS_VERSION));
        putVersion(token, MODE_VERSION, AppRoles.versionOf(client, user, activeMode));
    }

    /**
     * У токена ключа роль пользователя пустая — но проект может положить в claim role свою роль сервиса своим маппером
     * (education-platform: platform-service, hardcoded claim на клиенте ключа). Порядок мапперов одного приоритета в
     * Keycloak не задан: пустой список этого маппера затирал чужую роль у части ключей. Свою роль не затираем.
     */
    static void keepServiceRole(Map<String, Object> claims) {
        claims.putIfAbsent("role", List.of());
    }

    private static String staffLinkUserId(KeycloakSession session, UserModel user) {
        org.keycloak.models.FederatedIdentityModel link = session.users().getFederatedIdentity(session.getContext().getRealm(), user, StaffOnlyRules.STAFF_ALIAS);
        return link == null ? null : link.getUserId();
    }

    // Версия — число (миллисекунды); нет или не число — claim не кладётся (сервис считает её нулём).
    private static void putVersion(IDToken token, String claim, String value) {
        if (value == null) {
            return;
        }

        try {
            token.getOtherClaims().put(claim, Long.parseLong(value));
        } catch (NumberFormatException ignored) {
            // чужое значение атрибута — без версии
        }
    }
}
