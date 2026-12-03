package platform.keycloak.auth;

import org.keycloak.authentication.AuthenticationFlowContext;
import org.keycloak.authentication.authenticators.broker.AbstractIdpAuthenticator;
import org.keycloak.authentication.authenticators.broker.util.SerializedBrokeredIdentityContext;

/**
 * Внешние сервисы входа (Яндекс ID, Госуслуги): человекочитаемое имя по alias провайдера. Alias берётся из контекста
 * входа (того, что Keycloak получил от самого провайдера), а не из профиля человека: из профиля — ничего, кроме имени
 * сервиса, на экране и в письме с кодом не появляется (17.4).
 */
final class ExternalProviders {

    private ExternalProviders() {
    }

    /** Ключ сообщения с именем сервиса («Яндекс ID», «Госуслуги»); null — сервис неизвестен. */
    static String messageKey(String alias) {
        if (alias == null) {
            return null;
        }
        return switch (alias) {
            case "yandex" -> "platformSignInProviderYandex";
            case "esia" -> "platformSignInProviderEsia";
            default -> null;
        };
    }

    /** Alias провайдера, через которого человек пришёл (контекст входа); null — не найден. */
    static String alias(AuthenticationFlowContext context) {
        SerializedBrokeredIdentityContext broker = SerializedBrokeredIdentityContext.readFromAuthenticationSession(
            context.getAuthenticationSession(), AbstractIdpAuthenticator.BROKERED_CONTEXT_NOTE);
        return broker == null ? null : broker.getIdentityProviderId();
    }

    /** Alias для экрана темы: только известный сервис, иначе пусто (тема напишет «внешний сервис»). */
    static String knownAlias(String alias) {
        return messageKey(alias) == null ? "" : alias;
    }
}
