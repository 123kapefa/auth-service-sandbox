package platform.keycloak.auth;

import org.jboss.logging.Logger;
import org.keycloak.Config;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.KeycloakSessionFactory;
import org.keycloak.policy.PasswordPolicyProvider;
import org.keycloak.policy.PasswordPolicyProviderFactory;

/**
 * Политика паролей platformPwned (PwnedPasswordPolicyProvider). Адрес сервиса проверки — настройка плагина api-url
 * (KC_SPI_PASSWORD_POLICY__PLATFORM_PWNED__API_URL): не задан — {@value PwnedPasswords#DEFAULT_URL}; off — проверка выключена,
 * внешних вызовов нет (закрытые сети; пустое значение Keycloak считает «не задано», поэтому — off). Значение, не похожее на адрес http(s)
 * («false», «none», опечатка), — громкий ERROR в лог и проверка выключена (isAvailable = false). Проект включает политику
 * в настройках входа (PwnedSettingsResource), включена по умолчанию.
 */
public final class PwnedPasswordPolicyProviderFactory implements PasswordPolicyProviderFactory {

    private static final Logger LOG = Logger.getLogger(PwnedPasswordPolicyProviderFactory.class);

    private PwnedPasswords checker;
    private CodeMetrics metrics;

    @Override
    public String getId() {
        return PwnedPolicy.ID;
    }

    @Override
    public PasswordPolicyProvider create(KeycloakSession session) {
        return new PwnedPasswordPolicyProvider(session, checker, metrics);
    }

    @Override
    public void init(Config.Scope config) {
        metrics = CodeMetrics.global();
        String configured = config.get("api-url");
        String url = PwnedPasswords.resolveUrl(configured);
        if (url != null && !PwnedPasswords.isValidUrl(url)) {
            // Опечатка или «false»/«none»: молча «включённой» проверка быть не может, а выключать намеренно нужно словом off.
            LOG.errorf("Проверка паролей по базам утечек ВЫКЛЮЧЕНА: api-url=\"%s\" — не адрес http(s). Укажите адрес вида https://api.pwnedpasswords.com "
                + "или off, чтобы выключить проверку намеренно", configured);
            checker = null;
            return;
        }
        checker = url == null ? null : PwnedPasswords.create(url);
        LOG.infof("Проверка паролей по базам утечек: %s", url == null ? "выключена (api-url=off)" : "включена, сервис " + url);
    }

    @Override
    public void postInit(KeycloakSessionFactory factory) {
    }

    @Override
    public void close() {
    }

    /** Проверка не выключена настройкой адреса. */
    boolean isAvailable() {
        return checker != null;
    }

    @Override
    public String getDisplayName() {
        return "Проверка по базам утечек";
    }

    @Override
    public String getConfigType() {
        return PasswordPolicyProvider.STRING_CONFIG_TYPE;
    }

    @Override
    public String getDefaultConfigValue() {
        return "on";
    }

    @Override
    public boolean isMultiplSupported() {
        return false;
    }
}
