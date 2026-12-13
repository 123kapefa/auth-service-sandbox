package platform.keycloak.auth;

import java.util.ArrayList;
import java.util.List;

import org.keycloak.broker.oidc.KeycloakOIDCIdentityProviderFactory;
import org.keycloak.broker.oidc.OIDCIdentityProviderFactory;
import org.keycloak.broker.oidc.mappers.AbstractClaimMapper;
import org.keycloak.broker.provider.BrokeredIdentityContext;
import org.keycloak.broker.provider.ConfigConstants;
import org.keycloak.models.IdentityProviderMapperModel;
import org.keycloak.models.IdentityProviderSyncMode;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.RealmModel;
import org.keycloak.models.RoleModel;
import org.keycloak.models.UserModel;
import org.keycloak.models.utils.KeycloakModelUtils;
import org.keycloak.provider.ProviderConfigProperty;

/**
 * Роль админа проекта главному админу (19.2, ADR 0039; исправление по ревью 19.9). Стандартный «Claim to Role» при каждом входе через провайдер (синхронизация FORCE) снимает роль у
 * всех, у кого claim не совпал, — то есть у каждого обычного админа проекта, вошедшего через вход сотрудников, пропала бы выданная ему роль admin. Этот маппер снимает роль только
 * у того, кому выдал её сам: выдача помечается атрибутом {@link #GRANTED_ATTRIBUTE}. Роль, выданная человеку раньше (обычный админ, ставший главным), не помечается и при снятии
 * отметки главного админа остаётся.
 */
public final class MainAdminRoleMapper extends AbstractClaimMapper {

    public static final String PROVIDER_ID = "platform-main-admin-role";
    /** Атрибут аккаунта проекта: роль выдал этот маппер (и только такую он снимает). */
    static final String GRANTED_ATTRIBUTE = "platform.main_admin_role";
    static final String CLAIM_NAME = "main_admin";

    private static final List<ProviderConfigProperty> CONFIG = new ArrayList<>();

    static {
        ProviderConfigProperty role = new ProviderConfigProperty();
        role.setName(ConfigConstants.ROLE);
        role.setLabel("Роль");
        role.setHelpText("Роль, которую получает главный админ (клиентская: клиент.роль, например auth-api.admin).");
        role.setType(ProviderConfigProperty.ROLE_TYPE);
        CONFIG.add(role);
    }

    /** Что сделать с ролью при входе. */
    enum Action { GRANT, REVOKE, NONE }

    /**
     * @param mark        в токене staff отметка главного админа
     * @param hasRole     у человека уже есть эта роль напрямую
     * @param grantedByUs роль когда-то выдал этот маппер
     */
    static Action decide(boolean mark, boolean hasRole, boolean grantedByUs) {
        if (mark) {
            return hasRole ? Action.NONE : Action.GRANT;
        }
        return grantedByUs ? Action.REVOKE : Action.NONE;
    }

    @Override
    public String getId() {
        return PROVIDER_ID;
    }

    @Override
    public String[] getCompatibleProviders() {
        return new String[] {KeycloakOIDCIdentityProviderFactory.PROVIDER_ID, OIDCIdentityProviderFactory.PROVIDER_ID};
    }

    @Override
    public String getDisplayCategory() {
        return "Role Importer";
    }

    @Override
    public String getDisplayType() {
        return "Sandbox: роль главному админу";
    }

    @Override
    public String getHelpText() {
        return "Отметка главного админа (claim main_admin=true) выдаёт роль; снятая отметка отбирает только роль, выданную этим маппером.";
    }

    @Override
    public List<ProviderConfigProperty> getConfigProperties() {
        return CONFIG;
    }

    @Override
    public boolean supportsSyncMode(IdentityProviderSyncMode syncMode) {
        return true;
    }

    @Override
    public void importNewUser(KeycloakSession session, RealmModel realm, UserModel user, IdentityProviderMapperModel mapperModel, BrokeredIdentityContext context) {
        apply(realm, user, mapperModel, context);
    }

    @Override
    public void updateBrokeredUser(KeycloakSession session, RealmModel realm, UserModel user, IdentityProviderMapperModel mapperModel, BrokeredIdentityContext context) {
        apply(realm, user, mapperModel, context);
    }

    private static void apply(RealmModel realm, UserModel user, IdentityProviderMapperModel mapperModel, BrokeredIdentityContext context) {
        RoleModel role = KeycloakModelUtils.getRoleFromString(realm, mapperModel.getConfig().get(ConfigConstants.ROLE));
        if (role == null) {
            return;
        }
        Object claim = getClaimValue(context, CLAIM_NAME);
        boolean mark = claim != null && "true".equals(String.valueOf(claim));
        boolean grantedByUs = "true".equals(user.getFirstAttribute(GRANTED_ATTRIBUTE));
        switch (decide(mark, user.hasDirectRole(role), grantedByUs)) {
            case GRANT -> {
                user.grantRole(role);
                user.setSingleAttribute(GRANTED_ATTRIBUTE, "true");
            }
            case REVOKE -> {
                user.deleteRoleMapping(role);
                user.removeAttribute(GRANTED_ATTRIBUTE);
            }
            case NONE -> {
                // Метка «выдал маппер» снимается и тогда, когда роли уже нет (её сняли вручную): иначе она позже отобрала бы роль, выданную другим путём.
                if (!user.hasDirectRole(role) && grantedByUs) {
                    user.removeAttribute(GRANTED_ATTRIBUTE);
                }
            }
        }
    }
}
