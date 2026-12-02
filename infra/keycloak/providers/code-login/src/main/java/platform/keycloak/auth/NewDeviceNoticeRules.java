package platform.keycloak.auth;

import java.net.URI;
import java.text.MessageFormat;
import java.time.DateTimeException;
import java.time.Instant;
import java.time.ZoneId;
import java.time.format.DateTimeFormatter;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.Properties;
import java.util.regex.Pattern;

/**
 * Уведомление о входе с нового устройства (17.2) без Keycloak: проверка тела запроса, выбор канала и тексты. Сервис входа присылает событие new-device с
 * полями device (браузер и система), at (время входа, ISO-8601 UTC), place (подсеть IP со скрытыми частями) и link (страница «Устройства» кабинета);
 * решение «новое ли устройство», выключение человеком и ограничение частоты — на стороне сервиса, плагин только доставляет.
 */
final class NewDeviceNoticeRules {

    static final String EVENT = "new-device";
    static final String TEMPLATE = "platform-new-device.ftl";
    static final int MAX_DEVICE = 100;
    static final int MAX_LINK = 512;

    // Только подсеть вида 203.0.*.* или 2001:db8:* — точный адрес в письмо не попадает, даже если его пришлют.
    private static final Pattern PLACE = Pattern.compile("^[0-9a-fA-F.:]{1,32}\\*[0-9a-fA-F.:*]{0,16}$");

    private NewDeviceNoticeRules() {
    }

    /** Куда писать. */
    enum Channel {
        /** Письмо на подтверждённую почту. */
        EMAIL,
        /** Почты нет совсем — SMS (если есть бюджет). */
        SMS,
        /** Некуда. */
        NONE
    }

    /**
     * Письмо — только на подтверждённую почту. SMS — только когда подтверждённой почты нет совсем (непроверенный адрес — не повод тратить SMS и не адресат)
     * и есть номер. Нет ни того ни другого — писать некуда.
     */
    static Channel channel(String email, boolean emailVerified, String phone) {
        if (email != null && !email.isBlank() && emailVerified) {
            return Channel.EMAIL;
        }
        return phone != null && !phone.isBlank() ? Channel.SMS : Channel.NONE;
    }

    /** Тело годится: время разбирается, ссылка — http(s), подсеть — со скрытыми частями, длины ограничены. */
    static boolean valid(AccountNoticeResource.Notice notice) {
        if (parseTime(notice.at) == null || !validLink(notice.link)) {
            return false;
        }
        if (notice.device != null && notice.device.length() > MAX_DEVICE) {
            return false;
        }
        return notice.place == null || notice.place.isBlank() || PLACE.matcher(notice.place).matches();
    }

    static Instant parseTime(String at) {
        if (at == null || at.isBlank()) {
            return null;
        }
        try {
            return Instant.parse(at);
        } catch (DateTimeException e) {
            return null;
        }
    }

    static boolean validLink(String link) {
        if (link == null || link.isBlank() || link.length() > MAX_LINK) {
            return false;
        }
        try {
            URI uri = URI.create(link);
            return ("http".equals(uri.getScheme()) || "https".equals(uri.getScheme())) && uri.getHost() != null && uri.getUserInfo() == null;
        } catch (IllegalArgumentException e) {
            return false;
        }
    }

    /** «3 декабря 2026, 14:05 (Europe/Moscow)» — в поясе проекта (сутки бюджета кодов), по языку письма. */
    static String when(Instant at, ZoneId zone, Locale locale) {
        return DateTimeFormatter.ofPattern("d MMMM yyyy, HH:mm", locale).withZone(zone).format(at) + " (" + zone.getId() + ")";
    }

    /** Строки «Устройство: …», «Когда: …», «Сеть: …» (последней нет, если адрес неизвестен). */
    static List<String> details(Properties messages, Locale locale, AccountNoticeResource.Notice notice, ZoneId zone) {
        List<String> lines = new ArrayList<>();
        String device = notice.device == null || notice.device.isBlank()
            ? messages.getProperty("platformNewDeviceUnknownDevice", "?")
            : notice.device.trim();
        lines.add(format(messages, locale, "platformNewDeviceDeviceLine", device));
        lines.add(format(messages, locale, "platformNewDeviceWhenLine", when(parseTime(notice.at), zone, locale)));
        if (notice.place != null && !notice.place.isBlank()) {
            lines.add(format(messages, locale, "platformNewDevicePlaceLine", notice.place.trim()));
        }
        return lines;
    }

    /** Короткий текст SMS: что, когда и что делать; ссылка — в конце. */
    static String sms(Properties messages, Locale locale, String project, AccountNoticeResource.Notice notice, ZoneId zone) {
        String device = notice.device == null || notice.device.isBlank()
            ? messages.getProperty("platformNewDeviceUnknownDevice", "?")
            : notice.device.trim();
        return format(messages, locale, "platformNewDeviceSms", project, device, when(parseTime(notice.at), zone, locale), notice.link);
    }

    static String format(Properties messages, Locale locale, String key, Object... args) {
        return new MessageFormat(messages.getProperty(key, key), locale).format(args);
    }
}
