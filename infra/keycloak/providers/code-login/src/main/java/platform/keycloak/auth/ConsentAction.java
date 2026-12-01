package platform.keycloak.auth;

import java.time.Clock;

import org.jboss.logging.Logger;
import org.keycloak.authentication.RequiredActionContext;
import org.keycloak.authentication.RequiredActionProvider;
import org.keycloak.models.UserModel;
import org.keycloak.sessions.AuthenticationSessionModel;

/**
 * Согласие на обработку персональных данных (15.1): после входа любым способом, если проект включил согласие
 * (ConsentRules) и у человека нет согласия с текущей версией документа. Версия поменялась — спросим заново.
 * Не для действий из кабинета (kc_action) и не для служебных учёток.
 * <ul>
 *   <li>«Согласен» — версия, время и способ входа пишутся в атрибуты человека, в журнал Keycloak (событие
 *       CUSTOM_REQUIRED_ACTION: consent_version, consent_channel), вход продолжается.</li>
 *   <li>«Не согласен» — вход не продолжается: человек возвращается в приложение с ошибкой access_denied (так Keycloak
 *       прерывает действие через failure), в журнале — отказ с consent_declined; согласие не записывается и при
 *       следующем входе спросим снова.</li>
 * </ul>
 * Страница — platform-consent.ftl (атрибуты consentUrl, consentText, consentVersion).
 */
public final class ConsentAction implements RequiredActionProvider {

    static final String FORM = "platform-consent.ftl";
    static final String BUTTON_ACCEPT = "accept";
    static final String BUTTON_DECLINE = "decline";

    /** Заметка входа: версия документа, которую человек видит на экране (админ мог сменить её, пока он читал). */
    static final String NOTE_SHOWN = "platform.consent.shown";

    private static final Logger LOG = Logger.getLogger(ConsentAction.class);

    private final Clock clock;

    ConsentAction(Clock clock) {
        this.clock = clock;
    }

    @Override
    public void evaluateTriggers(RequiredActionContext context) {
        AuthenticationSessionModel auth = context.getAuthenticationSession();
        UserModel user = context.getUser();
        // kc_action не пропускаем: параметр задаёт тот, кто собирает ссылку входа, и «пропуск» стал бы обходом согласия.
        if (user.getServiceAccountClientLink() != null) {
            return;
        }
        ConsentRules.Settings settings = ConsentRules.read(context.getRealm()::getAttribute);
        if (settings.enabled() && ConsentRules.validate(settings) != null) {
            // Согласие включено, но настройки битые (правили атрибуты realm руками): людей не запираем, но админу об этом должно быть видно.
            LOG.warnf("Согласие включено в realm %s, но настройки неполные или неверные — согласие не запрашивается: %s",
                context.getRealm().getName(), ConsentRules.validate(settings));
        }
        if (ConsentRules.shouldAsk(settings, user.getFirstAttribute(ConsentRules.VERSION))) {
            auth.addRequiredAction(ConsentActionFactory.PROVIDER_ID);
        }
    }

    @Override
    public void requiredActionChallenge(RequiredActionContext context) {
        ConsentRules.Settings settings = ConsentRules.read(context.getRealm()::getAttribute);
        if (!ConsentRules.shouldAsk(settings, context.getUser().getFirstAttribute(ConsentRules.VERSION))) {
            // Согласие уже есть или проект его выключил, пока шёл вход.
            context.success();
            return;
        }
        context.getAuthenticationSession().setAuthNote(NOTE_SHOWN, settings.version());
        context.challenge(context.form()
            .setAttribute("consentUrl", settings.url())
            .setAttribute("consentText", settings.text())
            .setAttribute("consentVersion", settings.version())
            .createForm(FORM));
    }

    @Override
    public void processAction(RequiredActionContext context) {
        AuthenticationSessionModel auth = context.getAuthenticationSession();
        ConsentRules.Settings settings = ConsentRules.read(context.getRealm()::getAttribute);
        String shown = auth.getAuthNote(NOTE_SHOWN);
        var form = context.getHttpRequest().getDecodedFormParameters();
        if (shown == null || !shown.equals(settings.version())) {
            // Документ сменили, пока человек читал: согласие — только с тем, что он видел.
            requiredActionChallenge(context);
            return;
        }
        UserModel user = context.getUser();
        if (form.containsKey(BUTTON_DECLINE)) {
            auth.removeAuthNote(NOTE_SHOWN);
            context.getEvent().detail("consent_declined", "true").detail("consent_version", shown);
            LOG.infof("Отказ от согласия на обработку данных: %s, версия %s", user.getId(), shown);
            context.failure("Consent to personal data processing was declined");
            return;
        }
        if (!form.containsKey(BUTTON_ACCEPT)) {
            requiredActionChallenge(context);
            return;
        }
        String channel = ConsentChannel.of(auth);
        user.setSingleAttribute(ConsentRules.VERSION, shown);
        user.setSingleAttribute(ConsentRules.USER_AT, clock.instant().toString());
        user.setSingleAttribute(ConsentRules.USER_CHANNEL, channel);
        auth.removeAuthNote(NOTE_SHOWN);
        context.getEvent().detail("consent_version", shown).detail("consent_channel", channel);
        LOG.infof("Согласие на обработку данных: %s, версия %s, способ входа %s", user.getId(), shown, channel);
        context.success();
    }

    @Override
    public void close() {
        // ресурсов нет
    }
}
