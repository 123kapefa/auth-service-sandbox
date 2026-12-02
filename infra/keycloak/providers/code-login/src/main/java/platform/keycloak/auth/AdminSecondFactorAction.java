package platform.keycloak.auth;

import java.net.URI;

import jakarta.ws.rs.core.Response;
import jakarta.ws.rs.core.UriInfo;

import org.jboss.logging.Logger;
import org.keycloak.authentication.RequiredActionContext;
import org.keycloak.authentication.RequiredActionProvider;
import org.keycloak.common.ClientConnection;
import org.keycloak.events.EventBuilder;
import org.keycloak.forms.login.LoginFormsProvider;
import org.keycloak.http.HttpRequest;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.RealmModel;
import org.keycloak.models.RequiredActionConfigModel;
import org.keycloak.models.RequiredActionProviderModel;
import org.keycloak.models.RoleModel;
import org.keycloak.models.UserModel;
import org.keycloak.models.credential.OTPCredentialModel;
import org.keycloak.sessions.AuthenticationSessionModel;

/**
 * Второй фактор для ролей с правами управления (17.1, AdminSecondFactorRules): если проект включил требование, а у
 * человека с привилегированной ролью нет второго фактора, вход не завершается, пока он не настроит приложение-
 * аутентификатор (TOTP) или ключ доступа. Пропустить нельзя («Не сейчас» нет).
 * <p>
 * Экран platform-admin-second-factor.ftl — выбор способа; дальше работают стандартные действия Keycloak
 * CONFIGURE_TOTP и webauthn-register-passwordless, обёрнутые этим действием (как в PasskeyOfferAction): их страницы
 * получают атрибут platformAdminSecondFactor, и тема рисует их без «Отмены», с «Выбрать другой способ» (кнопка back).
 * Служебные учётки (ключи сервисов) и покупатели (нет привилегированных прав) не затронуты.
 */
public final class AdminSecondFactorAction implements RequiredActionProvider {

    static final String FORM = "platform-admin-second-factor.ftl";
    static final String BUTTON_CHOICE = "choice";
    static final String BUTTON_BACK = "back";
    static final String CHOICE_TOTP = "totp";
    static final String CHOICE_PASSKEY = "passkey";
    /** Атрибут страниц стандартных действий: они показываются как часть этого требования. */
    static final String ATTRIBUTE = "platformAdminSecondFactor";

    /** Заметка входа: выбранный способ (totp, passkey); нет — человек ещё выбирает. */
    private static final String NOTE_STEP = "platform.admin-second-factor.step";
    /** Заметка входа: второй фактор настроен в этом входе (триггеры проверяются после каждого действия — не по кругу). */
    private static final String NOTE_DONE = "platform.admin-second-factor.done";

    private static final String TOTP = "CONFIGURE_TOTP";
    private static final String REGISTER_PASSKEY = "webauthn-register-passwordless";
    private static final String PASSKEY_CREDENTIAL = "webauthn-passwordless";

    private static final Logger LOG = Logger.getLogger(AdminSecondFactorAction.class);

    @Override
    public void evaluateTriggers(RequiredActionContext context) {
        AuthenticationSessionModel auth = context.getAuthenticationSession();
        if (auth.getAuthNote(NOTE_DONE) == null && needsSetup(context)) {
            auth.addRequiredAction(AdminSecondFactorActionFactory.PROVIDER_ID);
        }
    }

    @Override
    public void requiredActionChallenge(RequiredActionContext context) {
        AuthenticationSessionModel auth = context.getAuthenticationSession();
        if (auth.getAuthNote(NOTE_DONE) != null || !needsSetup(context)) {
            context.success(); // настроили, пока шёл вход, или проект выключил требование
            return;
        }
        String step = auth.getAuthNote(NOTE_STEP);
        RequiredActionProvider delegate = step == null ? null : delegate(context.getSession(), step);
        if (delegate == null) {
            auth.removeAuthNote(NOTE_STEP);
            choose(context);
            return;
        }
        delegate.requiredActionChallenge(new Wrapped(context));
    }

    @Override
    public void processAction(RequiredActionContext context) {
        AuthenticationSessionModel auth = context.getAuthenticationSession();
        if (auth.getAuthNote(NOTE_DONE) != null || !needsSetup(context)) {
            context.success();
            return;
        }
        var form = context.getHttpRequest().getDecodedFormParameters();
        if (form.containsKey(BUTTON_BACK)) {
            auth.removeAuthNote(NOTE_STEP);
            choose(context);
            return;
        }
        String step = auth.getAuthNote(NOTE_STEP);
        if (step == null) {
            String choice = form.getFirst(BUTTON_CHOICE);
            if (choice == null || delegate(context.getSession(), choice) == null
                || (CHOICE_PASSKEY.equals(choice) && !passkeysEnabled(context.getRealm()))) {
                choose(context);
                return;
            }
            auth.setAuthNote(NOTE_STEP, choice);
            requiredActionChallenge(context);
            return;
        }
        RequiredActionProvider delegate = delegate(context.getSession(), step);
        if (delegate == null) {
            auth.removeAuthNote(NOTE_STEP);
            choose(context);
            return;
        }
        delegate.processAction(new Wrapped(context));
    }

    // Экран выбора: TOTP всегда; ключ доступа — если он включён в проекте.
    private static void choose(RequiredActionContext context) {
        UserModel user = context.getUser();
        context.challenge(context.form()
            .setAttribute("adminFactorPasskeyAvailable", Boolean.toString(passkeysEnabled(context.getRealm())))
            .setAttribute("adminFactorHasPasskey", Boolean.toString(hasPasskey(user)))
            .createForm(FORM));
    }

    private static boolean needsSetup(RequiredActionContext context) {
        UserModel user = context.getUser();
        RealmModel realm = context.getRealm();
        if (user.getServiceAccountClientLink() != null || !AdminSecondFactorRules.enabled(realm::getAttribute)) {
            return false;
        }
        return AdminSecondFactorRules.needsSetup(true, privileged(realm, user), hasTotp(user), hasPasskey(user),
            ConsentChannel.of(context.getAuthenticationSession()));
    }

    /**
     * Есть ли у человека роль с привилегированным правом в любом приложении проекта. hasRole учитывает роли, выданные
     * прямо, составные роли (права в составе роли), группы и роль по умолчанию.
     */
    static boolean privileged(RealmModel realm, UserModel user) {
        return realm.getClientsStream().anyMatch(client -> AdminSecondFactorRules.PRIVILEGED_PERMISSIONS.stream()
            .map(client::getRole)
            .anyMatch(role -> role != null && AppRoles.isPermission(role) && user.hasRole(role)));
    }

    private static boolean hasTotp(UserModel user) {
        return user.credentialManager().getStoredCredentialsByTypeStream(OTPCredentialModel.TYPE).findAny().isPresent();
    }

    private static boolean hasPasskey(UserModel user) {
        return user.credentialManager().getStoredCredentialsByTypeStream(PASSKEY_CREDENTIAL).findAny().isPresent();
    }

    // Ключи доступа включены в realm, и регистрация ключа — тоже.
    private static boolean passkeysEnabled(RealmModel realm) {
        RequiredActionProviderModel register = realm.getRequiredActionProviderByAlias(REGISTER_PASSKEY);
        return realm.getWebAuthnPolicyPasswordless().isPasskeysEnabled() && register != null && register.isEnabled();
    }

    private static RequiredActionProvider delegate(KeycloakSession session, String choice) {
        return switch (choice) {
            case CHOICE_TOTP -> session.getProvider(RequiredActionProvider.class, TOTP);
            case CHOICE_PASSKEY -> session.getProvider(RequiredActionProvider.class, REGISTER_PASSKEY);
            default -> null;
        };
    }

    @Override
    public void close() {
        // ресурсов нет
    }

    /** Контекст стандартного действия: у страниц — атрибут platformAdminSecondFactor; успех — отметка в входе и в журнале. */
    private record Wrapped(RequiredActionContext context) implements RequiredActionContext {

        @Override
        public LoginFormsProvider form() {
            return context.form().setAttribute(ATTRIBUTE, "true");
        }

        @Override
        public void success() {
            AuthenticationSessionModel auth = context.getAuthenticationSession();
            String step = auth.getAuthNote(NOTE_STEP);
            auth.setAuthNote(NOTE_DONE, "true");
            auth.removeAuthNote(NOTE_STEP);
            context.getEvent().detail("admin_second_factor", step == null ? "" : step);
            LOG.infof("Второй фактор для роли с правами управления настроен: %s, способ %s", context.getUser().getId(), step);
            context.success();
        }

        @Override
        public String getAction() {
            return context.getAction();
        }

        @Override
        public URI getActionUrl(String code) {
            return context.getActionUrl(code);
        }

        @Override
        public URI getActionUrl() {
            return context.getActionUrl();
        }

        @Override
        public Response getChallenge() {
            return context.getChallenge();
        }

        @Override
        public EventBuilder getEvent() {
            return context.getEvent();
        }

        @Override
        public UserModel getUser() {
            return context.getUser();
        }

        @Override
        public RealmModel getRealm() {
            return context.getRealm();
        }

        @Override
        public AuthenticationSessionModel getAuthenticationSession() {
            return context.getAuthenticationSession();
        }

        @Override
        public ClientConnection getConnection() {
            return context.getConnection();
        }

        @Override
        public UriInfo getUriInfo() {
            return context.getUriInfo();
        }

        @Override
        public KeycloakSession getSession() {
            return context.getSession();
        }

        @Override
        public HttpRequest getHttpRequest() {
            return context.getHttpRequest();
        }

        @Override
        public RequiredActionConfigModel getConfig() {
            return context.getConfig();
        }

        @Override
        public String generateCode() {
            return context.generateCode();
        }

        @Override
        public Status getStatus() {
            return context.getStatus();
        }

        @Override
        public String getErrorMessage() {
            return context.getErrorMessage();
        }

        @Override
        public void challenge(Response response) {
            context.challenge(response);
        }

        @Override
        public void failure(String errorMessage) {
            context.failure(errorMessage);
        }

        @Override
        public void cancel() {
            context.cancel();
        }

        @Override
        public void ignore() {
            context.ignore();
        }
    }
}
