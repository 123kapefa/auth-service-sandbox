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
 * Ссылка необязательна: сервис присылает её, только когда адрес кабинета известен надёжно (настройка проекта); нет ссылки — письмо с подсказкой «откройте раздел
 * «Устройства» в личном кабинете». Присланную ссылку плагин проверяет сам: https (http — только если realm не требует SSL), без логина и пробелов.
 */
final class NewDeviceNoticeRules {

    static final String EVENT = "new-device";
    /** Человек выключил уведомления о новых устройствах: ему сообщают письмом (SMS — как у new-device). */
    static final String EVENT_OFF = "new-device-notices-off";
    static final String TEMPLATE_OFF = "platform-new-device-notices-off.ftl";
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

    /**
     * Тело годится: время разбирается, ссылка (если есть) — https (http — при allowHttp), подсеть — со скрытыми частями, длины ограничены.
     *
     * @param allowHttp http допустим: realm не требует SSL (стенд, разработка)
     */
    static boolean valid(AccountNoticeResource.Notice notice, boolean allowHttp) {
        if (parseTime(notice.at) == null || (hasLink(notice.link) && !validLink(notice.link, allowHttp))) {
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

    static boolean hasLink(String link) {
        return link != null && !link.isBlank();
    }

    /** Ссылка из тела запроса: https (http — только allowHttp), есть хост, нет логина и пробелов. */
    static boolean validLink(String link, boolean allowHttp) {
        if (link == null || link.isBlank() || link.length() > MAX_LINK || link.chars().anyMatch(Character::isWhitespace)) {
            return false;
        }
        try {
            URI uri = URI.create(link);
            boolean scheme = "https".equals(uri.getScheme()) || (allowHttp && "http".equals(uri.getScheme()));
            return scheme && uri.getHost() != null && uri.getUserInfo() == null;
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
        String when = when(parseTime(notice.at), zone, locale);
        return hasLink(notice.link)
            ? format(messages, locale, "platformNewDeviceSms", project, device, when, notice.link)
            : format(messages, locale, "platformNewDeviceSmsNoLink", project, device, when);
    }

    /** Короткий текст SMS о выключенных уведомлениях. */
    static String smsOff(Properties messages, Locale locale, String project) {
        return format(messages, locale, "platformNewDeviceNoticesOffSms", project);
    }

    static String format(Properties messages, Locale locale, String key, Object... args) {
        return new MessageFormat(messages.getProperty(key, key), locale).format(args);
    }
}
