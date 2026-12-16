package platform.keycloak.auth;

import java.net.URI;

import jakarta.ws.rs.core.Response;
import jakarta.ws.rs.core.UriInfo;

import org.jboss.logging.Logger;
import org.keycloak.authentication.AuthenticationProcessor;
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
import org.keycloak.models.UserSessionModel;
import org.keycloak.models.UserModel;
import org.keycloak.models.credential.OTPCredentialModel;
import org.keycloak.services.managers.AuthenticationManager;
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
 * <p>
 * Если же фактор у человека уже есть, а в этом входе не предъявлен (только ключ доступа, вошли паролем/кодом/внешним
 * входом; открытая SSO-сессия без отметки фактора), новый фактор регистрировать НЕЛЬЗЯ: показывается экран без кнопок
 * настройки — «войдите ключом» или «войдите заново», вход не завершается (правила — в AdminSecondFactorRules).
 */
public final class AdminSecondFactorAction implements RequiredActionProvider {

    static final String FORM = "platform-admin-second-factor.ftl";
    static final String BUTTON_CHOICE = "choice";
    static final String BUTTON_BACK = "back";
    static final String CHOICE_TOTP = "totp";
    static final String CHOICE_PASSKEY = "passkey";
    /** Атрибут экрана: что показать — setup (выбор способа), key-only («войдите ключом»), sign-in-again («войдите заново»). */
    static final String ATTRIBUTE_MODE = "adminFactorMode";
    static final String MODE_SETUP = "setup";
    static final String MODE_KEY_ONLY = "key-only";
    static final String MODE_SIGN_IN_AGAIN = "sign-in-again";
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
        if (auth.getAuthNote(NOTE_DONE) != null) {
            return;
        }
        State state = state(context);
        if (state.requirement() != AdminSecondFactorRules.Requirement.NONE) {
            auth.addRequiredAction(AdminSecondFactorActionFactory.PROVIDER_ID);
        } else if (state.applies() && state.staffFactor()) {
            // Фактор предъявлен во входе сотрудников: запомнить в сессии для входов по SSO. Время для step-up (mfa_at) даёт заметка mfa_at из staff, не здесь.
            markPassed(context, auth, false);
        } else if (state.applies() && AdminSecondFactorRules.factorPresented(state.hasTotp(), state.channel())) {
            markPassed(context, auth, true); // фактор предъявлен (ключ или код из приложения): запомнить в сессии для входов по SSO
        }
    }

    @Override
    public void requiredActionChallenge(RequiredActionContext context) {
        AuthenticationSessionModel auth = context.getAuthenticationSession();
        State state = state(context);
        if (auth.getAuthNote(NOTE_DONE) != null || state.requirement() == AdminSecondFactorRules.Requirement.NONE) {
            context.success(); // настроили, пока шёл вход, или проект выключил требование
            return;
        }
        if (state.requirement() != AdminSecondFactorRules.Requirement.SETUP) {
            block(context, state);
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
        State state = state(context);
        if (auth.getAuthNote(NOTE_DONE) != null || state.requirement() == AdminSecondFactorRules.Requirement.NONE) {
            context.success();
            return;
        }
        if (state.requirement() != AdminSecondFactorRules.Requirement.SETUP) {
            // Фактор у человека уже есть: ничего регистрировать нельзя, любой запрос на этом экране — тот же экран.
            block(context, state);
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

    // Фактор есть, но не предъявлен: экран без настройки. Открытую SSO-сессию без отметки закрываем, иначе «войти заново» по ней же и вернётся.
    private static void block(RequiredActionContext context, State state) {
        if (ConsentChannel.SESSION.equals(state.channel())) {
            closeSsoSession(context);
        }
        boolean keyOnly = state.requirement() == AdminSecondFactorRules.Requirement.SIGN_IN_WITH_KEY;
        context.challenge(context.form()
            .setAttribute(ATTRIBUTE_MODE, keyOnly ? MODE_KEY_ONLY : MODE_SIGN_IN_AGAIN)
            .createForm(FORM));
    }

    // Экран выбора: TOTP всегда; ключ доступа — если он включён в проекте.
    private static void choose(RequiredActionContext context) {
        UserModel user = context.getUser();
        context.challenge(context.form()
            .setAttribute(ATTRIBUTE_MODE, MODE_SETUP)
            .setAttribute("adminFactorPasskeyAvailable", Boolean.toString(passkeysEnabled(context.getRealm())))
            .setAttribute("adminFactorHasPasskey", Boolean.toString(hasPasskey(user)))
            .createForm(FORM));
    }

    /** Всё, что нужно правилам, за один раз. applies — требование включено и касается человека. */
    private record State(AdminSecondFactorRules.Requirement requirement, boolean applies, boolean hasTotp, String channel, boolean staffFactor) {
    }

    private static State state(RequiredActionContext context) {
        UserModel user = context.getUser();
        RealmModel realm = context.getRealm();
        String channel = ConsentChannel.of(context.getAuthenticationSession());
        boolean enabled = AdminSecondFactorRules.enabled(realm::getAttribute);
        boolean service = user.getServiceAccountClientLink() != null;
        if (!enabled || service || !privileged(realm, user)) {
            return new State(AdminSecondFactorRules.Requirement.NONE, false, false, channel, false);
        }
        boolean totp = hasTotp(user);
        boolean sessionPassed = ConsentChannel.SESSION.equals(channel) && ssoSessionPassed(context);
        // Вход через вход сотрудников с отметкой фактора: пароль и второй фактор человек уже подтвердил там (ADR 0039).
        var notes = context.getAuthenticationSession().getUserSessionNotes();
        boolean staffChannel = ConsentChannel.external(StaffOnlyRules.STAFF_ALIAS).equals(channel);
        boolean viaStaffBroker = staffChannel && StaffOnlyRules.viaStaff(context.getAuthenticationSession().getAuthNote(AuthenticationProcessor.BROKER_USER_ID),
            AppRolesMapper.staffLinkUserId(context.getSession(), user));
        boolean staffFactor = AdminSecondFactorRules.staffFactor(channel, notes.get(SecondFactorAt.STAFF_NOTE), notes.get(AdminSecondFactorRules.STAFF_FACTOR_NOTE), viaStaffBroker);
        if (staffChannel && !viaStaffBroker) {
            LOG.debugf("Канал входа сотрудников без совпадения идентификатора брокера с привязкой: отметка фактора не принимается (пользователь %s)", user.getId());
        }
        return new State(
            AdminSecondFactorRules.evaluate(true, false, true, totp, hasPasskey(user), passkeysSignInEnabled(realm), channel, sessionPassed, staffFactor),
            true, totp, channel, staffFactor);
    }

    // Открытая SSO-сессия этого человека (по cookie запроса), если она есть.
    private static UserSessionModel ssoSession(RequiredActionContext context) {
        try {
            AuthenticationManager.AuthResult result =
                AuthenticationManager.authenticateIdentityCookie(context.getSession(), context.getRealm(), true);
            return result != null && result.getSession() != null && result.getUser() != null
                && result.getUser().getId().equals(context.getUser().getId()) ? result.getSession() : null;
        } catch (RuntimeException e) {
            LOG.debugf("Открытая сессия не прочитана: %s", e.getClass().getSimpleName());
            return null; // консервативно: сессии нет — отметки тоже нет
        }
    }

    private static boolean ssoSessionPassed(RequiredActionContext context) {
        UserSessionModel session = ssoSession(context);
        return session != null && AdminSecondFactorRules.SESSION_NOTE_VALUE.equals(session.getNote(AdminSecondFactorRules.SESSION_NOTE));
    }

    // Второй фактор предъявлен или настроен: отметка в этом входе (перейдёт в сессию при её создании) и в уже открытой сессии.
    // stepUp — ещё и время для step-up (mfa_at): только когда фактор ПРЕДЪЯВЛЕН, не когда его только что завели.
    private static void markPassed(RequiredActionContext context, AuthenticationSessionModel auth, boolean stepUp) {
        markPassed(auth, ssoSession(context), stepUp);
    }

    // Отдельно от контекста Keycloak — чтобы проверить тестом, что настройка фактора время step-up не ставит.
    static void markPassed(AuthenticationSessionModel auth, UserSessionModel session, boolean stepUp) {
        auth.setUserSessionNote(AdminSecondFactorRules.SESSION_NOTE, AdminSecondFactorRules.SESSION_NOTE_VALUE);
        if (stepUp) {
            SecondFactorAt.mark(auth);
        }
        if (session != null) {
            session.setNote(AdminSecondFactorRules.SESSION_NOTE, AdminSecondFactorRules.SESSION_NOTE_VALUE);
            if (stepUp) {
                SecondFactorAt.mark(session);
            }
        }
    }

    private static void closeSsoSession(RequiredActionContext context) {
        UserSessionModel session = ssoSession(context);
        if (session == null) {
            return;
        }
        AuthenticationManager.backchannelLogout(context.getSession(), context.getRealm(), session, context.getUriInfo(),
            context.getConnection(), context.getHttpRequest().getHttpHeaders(), true);
        LOG.infof("Открытая сессия без второго фактора закрыта: %s", context.getUser().getId());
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

    // Войти ключом доступа можно: ключи включены в realm.
    private static boolean passkeysSignInEnabled(RealmModel realm) {
        return realm.getWebAuthnPolicyPasswordless().isPasskeysEnabled();
    }

    // Ключи доступа включены в realm, и регистрация ключа — тоже.
    private static boolean passkeysEnabled(RealmModel realm) {
        RequiredActionProviderModel register = realm.getRequiredActionProviderByAlias(REGISTER_PASSKEY);
        return passkeysSignInEnabled(realm) && register != null && register.isEnabled();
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
            // Настроили фактор — сессия считается подтверждённой для требования 17.1, но НЕ для step-up (mfa_at): иначе украденная
            // сессия админа без фактора завела бы свой TOTP и сразу получила бы подтверждение «вторым фактором».
            markPassed(context, auth, false);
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
