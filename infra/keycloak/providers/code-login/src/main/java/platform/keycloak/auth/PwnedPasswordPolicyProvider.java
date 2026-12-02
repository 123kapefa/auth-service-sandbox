package platform.keycloak.auth;

import org.jboss.logging.Logger;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.RealmModel;
import org.keycloak.models.UserModel;
import org.keycloak.policy.PasswordPolicyProvider;
import org.keycloak.policy.PolicyError;

/**
 * Политика паролей realm platformPwned: пароль из известных утечек не принимается. Keycloak применяет её везде, где пароль
 * ставится или меняется (смена при входе и из кабинета, «Забыли пароль», регистрация, Admin API). Вход по уже существующему
 * паролю она не трогает — пароль там проверяется, а не ставится. Сервис проверки недоступен — пароль принимается (WARN без пароля и хеша).
 */
final class PwnedPasswordPolicyProvider implements PasswordPolicyProvider {

    /** Ключ сообщения темы входа: «Этот пароль найден в известных утечках — выберите другой». */
    static final String MESSAGE = "invalidPasswordPwnedMessage";

    private static final Logger LOG = Logger.getLogger(PwnedPasswordPolicyProvider.class);

    private final KeycloakSession session;
    private final PwnedPasswords checker;
    private final CodeMetrics metrics;

    /** @param checker null — проверка выключена настройкой адреса (закрытая сеть). */
    PwnedPasswordPolicyProvider(KeycloakSession session, PwnedPasswords checker, CodeMetrics metrics) {
        this.session = session;
        this.checker = checker;
        this.metrics = metrics;
    }

    @Override
    public PolicyError validate(RealmModel realm, UserModel user, String password) {
        return check(realm, password);
    }

    @Override
    public PolicyError validate(String user, String password) {
        return check(session.getContext().getRealm(), password);
    }

    @Override
    public Object parseConfig(String value) {
        return value == null || value.isBlank() ? "on" : value.strip();
    }

    @Override
    public void close() {
    }

    private PolicyError check(RealmModel realm, String password) {
        if (checker == null || password == null || password.isEmpty()) {
            return null;
        }
        String name = realm == null ? "" : realm.getName();
        PwnedPasswords.Result result = checker.check(password);
        switch (result) {
            case PWNED:
                metrics.pwnedCheck(name, "checked_pwned");
                return new PolicyError(MESSAGE);
            case CLEAN:
                metrics.pwnedCheck(name, "checked_clean");
                return null;
            default:
                metrics.pwnedCheck(name, "error");
                LOG.warnf("Проверка пароля по базам утечек недоступна (проект %s): пароль принят без проверки", name);
                return null;
        }
    }
}
