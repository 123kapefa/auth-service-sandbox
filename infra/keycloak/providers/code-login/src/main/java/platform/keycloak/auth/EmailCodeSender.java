package platform.keycloak.auth;

import java.io.IOException;
import java.text.MessageFormat;
import java.util.HashMap;
import java.util.Locale;
import java.util.Map;
import java.util.Properties;

import org.jboss.logging.Logger;
import org.keycloak.authentication.AuthenticationFlowContext;
import org.keycloak.email.EmailException;
import org.keycloak.email.EmailSenderProvider;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.RealmModel;
import org.keycloak.theme.FreeMarkerException;
import org.keycloak.theme.Theme;
import org.keycloak.theme.beans.MessageFormatterMethod;
import org.keycloak.theme.freemarker.FreeMarkerProvider;

/**
 * Код письмом через SMTP realm (в песочнице — Mailpit). Письмо — шаблон темы писем realm (platform-login-code.ftl,
 * html и text), как у писем Keycloak. Их EmailTemplateProvider ждёт пользователя, а неизвестной почте код уходит
 * до его создания — поэтому шаблон обрабатывается здесь, на языке страницы входа.
 */
final class EmailCodeSender implements CodeSender {

    private static final Logger LOG = Logger.getLogger(EmailCodeSender.class);
    private static final String TEMPLATE = "platform-login-code.ftl";

    private final long ttlMinutes;
    private final boolean link;

    EmailCodeSender(CodePolicy policy) {
        this(policy, false);
    }

    /** @param link код подтверждения привязки внешнего входа (17.4): в письме — об этом, а не о входе */
    EmailCodeSender(CodePolicy policy, boolean link) {
        this.ttlMinutes = policy.ttl().toMinutes();
        this.link = link;
    }

    @Override
    public boolean send(AuthenticationFlowContext context, String target, String code) {
        KeycloakSession session = context.getSession();
        RealmModel realm = context.getRealm();
        try {
            Locale locale = session.getContext().resolveLocale(null);
            Theme theme = session.theme().getTheme(Theme.Type.EMAIL);
            Properties messages = theme.getEnhancedMessages(realm, locale);
            // Оформление — как у остальных писем (BrandingEmailTemplateProvider): приложения, если вход в него.
            Map<String, Object> branding =
                BrandingResolver.forEmail(session, realm, BrandingResolver.app(context.getAuthenticationSession()));
            String realmName = (String) branding.get("name");

            Map<String, Object> attributes = new HashMap<>();
            attributes.put("locale", locale);
            attributes.put("realmName", realmName);
            attributes.put("branding", branding);
            attributes.put("msg", new MessageFormatterMethod(locale, messages));
            attributes.put("code", code);
            attributes.put("ttlMinutes", ttlMinutes);
            attributes.put("linkCode", link);
            if (link) {
                // К чему привязывают: имя сервиса из контекста входа («Яндекс ID», «Госуслуги»), не из профиля человека.
                String key = ExternalProviders.messageKey(ExternalProviders.alias(context));
                attributes.put("linkProvider", messages.getProperty(key == null ? "platformLinkProviderUnknown" : key,
                    key == null ? "platformLinkProviderUnknown" : key));
            }

            FreeMarkerProvider freeMarker = session.getProvider(FreeMarkerProvider.class);
            String html = freeMarker.processTemplate(attributes, "html/" + TEMPLATE, theme);
            String text = freeMarker.processTemplate(attributes, "text/" + TEMPLATE, theme);
            String subjectKey = link ? "platformLinkCodeEmailSubject" : "platformCodeEmailSubject";
            String subject = new MessageFormat(messages.getProperty(subjectKey, subjectKey), locale)
                .format(new Object[] {realmName});

            session.getProvider(EmailSenderProvider.class).send(realm.getSmtpConfig(), target, subject, text, html);
            return true;
        } catch (EmailException | IOException | FreeMarkerException e) {
            LOG.warnf("Не удалось отправить код на %s: %s", PersonalData.maskEmail(target), PersonalData.errorType(e));
            return false;
        }
    }
}
