package platform.keycloak.auth;

import java.net.URI;
import java.net.URISyntaxException;
import java.util.function.Function;

/**
 * Согласие на обработку персональных данных (15.1), без Keycloak: настройки проекта (атрибуты realm platform.consent.*),
 * когда спрашивать человека и проверка настроек перед сохранением. По умолчанию выключено — вход существующих проектов
 * не меняется.
 */
final class ConsentRules {

    static final String ENABLED = "platform.consent.enabled";
    /** Версия документа: сменилась — согласие запрашивается заново. Атрибут realm и атрибут человека — одно имя. */
    static final String VERSION = "platform.consent.version";
    static final String URL = "platform.consent.url";
    static final String TEXT = "platform.consent.text";
    /** Атрибуты человека: когда (ISO-время) и каким способом входа он согласился; пишет только ConsentAction. */
    static final String USER_AT = "platform.consent.at";
    static final String USER_CHANNEL = "platform.consent.channel";

    static final int MAX_VERSION = 64;
    static final int MAX_TEXT = 2000;
    static final int MAX_URL = 2000;

    private ConsentRules() {
    }

    /** Настройки согласия проекта; version, url и text — пустые строки, если не заданы. */
    record Settings(boolean enabled, String version, String url, String text) {
    }

    static Settings read(Function<String, String> attribute) {
        return new Settings(Boolean.parseBoolean(attribute.apply(ENABLED)), blankToEmpty(attribute.apply(VERSION)),
            blankToEmpty(attribute.apply(URL)), blankToEmpty(attribute.apply(TEXT)));
    }

    /**
     * Спрашивать ли согласие: включено, настройки целые (версия и ссылка есть — иначе спрашивать нечего, а входить
     * людям надо) и у человека нет согласия с текущей версией.
     *
     * @param givenVersion версия из атрибута человека (нет — не соглашался)
     */
    static boolean shouldAsk(Settings settings, String givenVersion) {
        if (!settings.enabled() || validate(settings) != null) {
            return false;
        }
        return givenVersion == null || !givenVersion.equals(settings.version());
    }

    /**
     * Проверка настроек перед сохранением.
     *
     * @return текст ошибки для админки; null — настройки верные
     */
    static String validate(Settings settings) {
        if (settings.version().length() > MAX_VERSION) {
            return "Версия документа — не длиннее " + MAX_VERSION + " символов.";
        }
        if (settings.text().length() > MAX_TEXT) {
            return "Текст над кнопками — не длиннее " + MAX_TEXT + " символов.";
        }
        if (!settings.url().isEmpty() && !httpsUrl(settings.url())) {
            return "Ссылка на документ должна начинаться с https://.";
        }
        if (settings.enabled() && settings.version().isEmpty()) {
            return "Укажите версию документа: когда она меняется, согласие запрашивается заново.";
        }
        if (settings.enabled() && settings.url().isEmpty()) {
            return "Укажите ссылку на документ о персональных данных.";
        }
        return null;
    }

    /** Ссылка https с адресом сайта, без пробелов и управляющих символов. */
    static boolean httpsUrl(String value) {
        if (value.length() > MAX_URL || value.chars().anyMatch(c -> c <= ' ' || c == 0x7f)) {
            return false;
        }
        try {
            URI uri = new URI(value);
            return "https".equalsIgnoreCase(uri.getScheme()) && uri.getHost() != null && !uri.getHost().isEmpty();
        } catch (URISyntaxException e) {
            return false;
        }
    }

    private static String blankToEmpty(String value) {
        return value == null ? "" : value.strip();
    }
}
