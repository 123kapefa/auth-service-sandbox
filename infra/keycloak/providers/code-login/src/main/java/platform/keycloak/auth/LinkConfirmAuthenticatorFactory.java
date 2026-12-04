package platform.keycloak.auth;

import java.util.List;

import org.keycloak.Config;
import org.keycloak.authentication.Authenticator;
import org.keycloak.authentication.AuthenticatorFactory;
import org.keycloak.models.AuthenticationExecutionModel.Requirement;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.KeycloakSessionFactory;
import org.keycloak.provider.ProviderConfigProperty;

/** Шаг «подтвердите, что учётная запись ваша» при привязке внешнего входа: пароль или код (см. LinkConfirmAuthenticator). */
public final class LinkConfirmAuthenticatorFactory implements AuthenticatorFactory {

    public static final String PROVIDER_ID = "platform-link-confirm";

    private static final Requirement[] REQUIREMENTS = {Requirement.REQUIRED, Requirement.DISABLED};

    @Override
    public String getId() {
        return PROVIDER_ID;
    }

    @Override
    public String getDisplayType() {
        return "Platform: подтверждение учётной записи при привязке внешнего входа (пароль или код)";
    }

    @Override
    public String getHelpText() {
        return "Пароль от существующей учётной записи; у кого пароля нет — код на её подтверждённую почту или номер.";
    }

    @Override
    public String getReferenceCategory() {
        return null;
    }

    @Override
    public Requirement[] getRequirementChoices() {
        return REQUIREMENTS;
    }

    @Override
    public boolean isConfigurable() {
        return false;
    }

    @Override
    public boolean isUserSetupAllowed() {
        return false;
    }

    @Override
    public List<ProviderConfigProperty> getConfigProperties() {
        return List.of();
    }

    @Override
    public Authenticator create(KeycloakSession session) {
        CodeLoginAuthenticatorFactory codeLogin = AccountNotices.codeLogin(session);
        LinkCodeStep code = codeLogin == null ? null
            : new LinkCodeStep(codeLogin.dispatcher(), new EmailCodeSender(CodePolicy.PRODUCTION, true));
        return new LinkConfirmAuthenticator(new LinkPasswordForm(session), code);
    }

    @Override
    public void init(Config.Scope config) {
        // настроек нет
    }

    @Override
    public void postInit(KeycloakSessionFactory factory) {
        // зависимостей от других провайдеров нет
    }

    @Override
    public void close() {
        // ресурсов нет
    }
}
