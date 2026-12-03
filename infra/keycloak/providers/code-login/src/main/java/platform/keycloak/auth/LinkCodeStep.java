package platform.keycloak.auth;

import java.util.Optional;

import jakarta.ws.rs.core.MultivaluedMap;
import jakarta.ws.rs.core.Response;

import org.keycloak.authentication.AuthenticationFlowContext;
import org.keycloak.authentication.AuthenticationFlowError;
import org.keycloak.events.Errors;
import org.keycloak.forms.login.LoginFormsProvider;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.RealmModel;
import org.keycloak.models.UserModel;
import org.keycloak.services.messages.Messages;

/**
 * Подтверждение привязки внешнего входа кодом (17.4) — для тех, у кого нет пароля, которым можно войти (LinkConfirmRules).
 * Код уходит на подтверждённую почту или номер ЭТОЙ учётной записи — той, что нашёл Keycloak, — и никуда больше: адрес
 * из профиля Яндекса или Госуслуг не используется. Отправка, паузы, лимиты по номеру и IP, капча, бюджет SMS и проверка
 * кода — те же, что у входа по коду (CodeDispatcher), но коды свои (CodeStore.LINK): код входа привязку не подтверждает.
 * Экран — platform-code-login.ftl с признаком codeLink: тема пишет «Подтвердите привязку». Адрес на экране скрыт частично:
 * человек ещё не доказал, что аккаунт его. Ошибки кода — те же, что у входа.
 */
final class LinkCodeStep {

    private final CodeDispatcher codes;
    private final CodeSender email;

    LinkCodeStep(CodeDispatcher codes, CodeSender email) {
        this.codes = codes;
        this.email = email;
    }

    void authenticate(AuthenticationFlowContext context, UserModel user) {
        Optional<CodeTarget> target = target(context, user);
        if (target.isEmpty()) {
            noChannel(context, user);
            return;
        }
        send(context, target.get(), false);
    }

    void action(AuthenticationFlowContext context, UserModel user) {
        Optional<CodeTarget> found = target(context, user);
        if (found.isEmpty()) {
            noChannel(context, user);
            return;
        }
        CodeTarget target = found.get();
        MultivaluedMap<String, String> formData = context.getHttpRequest().getDecodedFormParameters();
        if (formData.containsKey(CodeLoginAuthenticator.BUTTON_RESEND) || formData.containsKey(CodeLoginAuthenticator.BUTTON_SEND_SMS)) {
            send(context, target, formData.containsKey(CodeLoginAuthenticator.BUTTON_SEND_SMS));
            return;
        }
        CodeStore store = new CodeStore(context.getSession(), context.getRealm(), CodeStore.LINK);
        CodeState current = store.load(target);
        context.getEvent().user(user);
        switch (codes.verify(store, target, formData.getFirst(CodeLoginAuthenticator.FIELD_CODE))) {
            case CodeRules.VerifyResult.Success ignored -> {
                codes.verified(context.getSession(), context.getRealm(), CodeDispatcher.delivery(target, current));
                if (!user.isEnabled()) {
                    context.getEvent().error(Errors.USER_DISABLED);
                    Response challenge = form(context, target, current).setError(Messages.ACCOUNT_DISABLED).createForm(CodeLoginAuthenticator.FORM);
                    context.failureChallenge(AuthenticationFlowError.USER_DISABLED, challenge);
                    return;
                }
                LinkNotice.send(context, user);
                context.success();
            }
            case CodeRules.VerifyResult.Wrong wrong ->
                fail(context, target, wrong.state(), "platformCodeWrong", wrong.attemptsLeft());
            case CodeRules.VerifyResult.LockedNow locked ->
                fail(context, target, locked.state(), "platformCodeLocked", locked.retryAfterSeconds());
            case CodeRules.VerifyResult.Locked locked ->
                fail(context, target, current, "platformCodeLocked", locked.retryAfterSeconds());
            case CodeRules.VerifyResult.NoActiveCode ignored -> fail(context, target, current, "platformCodeExpired");
        }
    }

    /** Куда слать код: из аккаунта (LinkConfirmRules.target), с учётом выключенных способов человека и проекта. */
    static Optional<CodeTarget> target(AuthenticationFlowContext context, UserModel user) {
        KeycloakSession session = context.getSession();
        RealmModel realm = context.getRealm();
        return LinkConfirmRules.target(user.getEmail(), user.isEmailVerified(), AccountNotices.phone(user),
            SignInMethods.isDisabled(session, realm, user, SignInMethods.EMAIL_CODE),
            SignInMethods.isDisabled(session, realm, user, SignInMethods.PHONE_CODE));
    }

    private void send(AuthenticationFlowContext context, CodeTarget target, boolean smsRequested) {
        CodeDispatcher.Request request = new CodeDispatcher.Request(context.getSession(), context.getRealm(),
            new CodeStore(context.getSession(), context.getRealm(), CodeStore.LINK), target, context.getConnection().getRemoteAddr(),
            context.getHttpRequest().getDecodedFormParameters().getFirst(CaptchaVerifier.FIELD));
        CodeDispatcher.Outcome outcome = codes.send(request, smsRequested, false, (to, code) -> email.send(context, to, code));
        LoginFormsProvider form = form(context, target, outcome.state());
        CodeDispatcher.present(form, outcome, smsRequested);
        context.challenge(form.createForm(CodeLoginAuthenticator.FORM));
    }

    private void fail(AuthenticationFlowContext context, CodeTarget target, CodeState state, String message, Object... parameters) {
        context.getEvent().error(Errors.INVALID_USER_CREDENTIALS);
        Response challenge = form(context, target, state).setError(message, parameters).createForm(CodeLoginAuthenticator.FORM);
        context.failureChallenge(AuthenticationFlowError.INVALID_CREDENTIALS, challenge);
    }

    // Подтвердить нечем: нет подтверждённой почты и номера (или вход по коду на них выключен). Человек уже знает, что его
    // телефон или почта нашли аккаунт, — страница ничего нового не раскрывает.
    private static void noChannel(AuthenticationFlowContext context, UserModel user) {
        context.getEvent().user(user).detail(SignInMethods.EVENT_REASON, "link_no_code_channel");
        context.getEvent().error(Errors.NOT_ALLOWED);
        Response page = context.form().setError("platformLinkNoChannel").createErrorPage(Response.Status.FORBIDDEN);
        context.failureChallenge(AuthenticationFlowError.INVALID_USER, page);
    }

    private LoginFormsProvider form(AuthenticationFlowContext context, CodeTarget target, CodeState state) {
        LoginFormsProvider form = context.form().setExecution(context.getExecution().getId());
        codes.screen(context.getSession(), context.getRealm(), context.getConnection().getRemoteAddr(), target, state, target.masked())
            .forEach(form::setAttribute);
        form.setAttribute("codeLink", "true");
        return form;
    }
}
