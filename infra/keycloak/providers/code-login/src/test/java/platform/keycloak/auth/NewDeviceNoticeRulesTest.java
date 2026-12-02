package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.time.Instant;
import java.time.ZoneId;
import java.util.List;
import java.util.Locale;
import java.util.Properties;

import org.junit.jupiter.api.Test;

import platform.keycloak.auth.NewDeviceNoticeRules.Channel;

/** Уведомление о входе с нового устройства (17.2): тело запроса, канал, тексты, событие в списке ресурса. */
class NewDeviceNoticeRulesTest {

    private static final Locale RU = Locale.forLanguageTag("ru");
    private static final ZoneId MOSCOW = ZoneId.of("Europe/Moscow");

    private static AccountNoticeResource.Notice notice(String device, String at, String place, String link) {
        AccountNoticeResource.Notice notice = new AccountNoticeResource.Notice();
        notice.event = NewDeviceNoticeRules.EVENT;
        notice.device = device;
        notice.at = at;
        notice.place = place;
        notice.link = link;
        return notice;
    }

    // Тексты темы писем (login-theme/src/email/messages/messages_ru.properties) — те же, что у письма и SMS.
    private static Properties messagesRu() {
        Properties messages = new Properties();
        messages.setProperty("platformNewDeviceDeviceLine", "Устройство: {0}");
        messages.setProperty("platformNewDeviceWhenLine", "Когда: {0}");
        messages.setProperty("platformNewDevicePlaceLine", "Сеть: {0}");
        messages.setProperty("platformNewDeviceUnknownDevice", "не удалось определить");
        messages.setProperty("platformNewDeviceSms", "В {0} вход с нового устройства: {1}, {2}. Не вы? Закройте сессию и смените пароль: {3}");
        return messages;
    }

    @Test
    void channel_verifiedEmail_isEmail_evenWithPhone() {
        assertEquals(Channel.EMAIL, NewDeviceNoticeRules.channel("a@example.com", true, "79990000001"));
    }

    @Test
    void channel_unverifiedEmail_withPhone_isSms() {
        assertEquals(Channel.SMS, NewDeviceNoticeRules.channel("a@example.com", false, "79990000001"));
    }

    @Test
    void channel_noEmail_withPhone_isSms() {
        assertEquals(Channel.SMS, NewDeviceNoticeRules.channel(null, false, "79990000001"));
        assertEquals(Channel.SMS, NewDeviceNoticeRules.channel(" ", true, "79990000001"));
    }

    @Test
    void channel_nothing_isNone() {
        assertEquals(Channel.NONE, NewDeviceNoticeRules.channel(null, false, null));
        assertEquals(Channel.NONE, NewDeviceNoticeRules.channel("a@example.com", false, " "));
    }

    @Test
    void valid_fullBody_ok_placeOptional() {
        assertTrue(NewDeviceNoticeRules.valid(notice("Chrome · macOS", "2026-12-03T11:05:00.123Z", "203.0.*.*", "https://id.example.com/account/devices")));
        assertTrue(NewDeviceNoticeRules.valid(notice(null, "2026-12-03T11:05:00Z", null, "http://localhost:8080/account/devices")));
        assertTrue(NewDeviceNoticeRules.valid(notice("Firefox · Linux", "2026-12-03T11:05:00Z", "2001:db8:*", "https://id.example.com/account/devices")));
    }

    @Test
    void valid_rejectsBadTimeLinkAndExactIp() {
        String link = "https://id.example.com/account/devices";
        assertFalse(NewDeviceNoticeRules.valid(notice("x", "вчера", "203.0.*.*", link)));
        assertFalse(NewDeviceNoticeRules.valid(notice("x", null, "203.0.*.*", link)));
        assertFalse(NewDeviceNoticeRules.valid(notice("x", "2026-12-03T11:05:00Z", "203.0.*.*", "javascript:alert(1)")));
        assertFalse(NewDeviceNoticeRules.valid(notice("x", "2026-12-03T11:05:00Z", "203.0.*.*", "https://user:pass@id.example.com/")));
        assertFalse(NewDeviceNoticeRules.valid(notice("x", "2026-12-03T11:05:00Z", "203.0.*.*", null)));
        // точный IP в письмо не попадает, даже если его прислали
        assertFalse(NewDeviceNoticeRules.valid(notice("x", "2026-12-03T11:05:00Z", "203.0.113.5", link)));
        assertFalse(NewDeviceNoticeRules.valid(notice("x", "2026-12-03T11:05:00Z", "2001:db8:85a3:8d3:1319:8a2e:370:7348", link)));
        assertFalse(NewDeviceNoticeRules.valid(notice("x".repeat(NewDeviceNoticeRules.MAX_DEVICE + 1), "2026-12-03T11:05:00Z", null, link)));
    }

    @Test
    void event_isAcceptedByResource() {
        assertTrue(AccountNoticeResource.EVENTS.contains(NewDeviceNoticeRules.EVENT));
        assertTrue(AccountNoticeResource.validMethod(notice("Chrome · macOS", "2026-12-03T11:05:00Z", null, "https://id.example.com/account/devices")));
        assertFalse(AccountNoticeResource.validMethod(notice("Chrome · macOS", "не время", null, "https://id.example.com/account/devices")));
    }

    @Test
    void when_inProjectZone_byLanguage() {
        assertEquals("3 декабря 2026, 14:05 (Europe/Moscow)", NewDeviceNoticeRules.when(Instant.parse("2026-12-03T11:05:00Z"), MOSCOW, RU));
    }

    @Test
    void details_deviceWhenPlace_andUnknownDevice_withoutPlace() {
        Properties messages = messagesRu();
        List<String> full = NewDeviceNoticeRules.details(messages, RU,
            notice("Chrome · macOS", "2026-12-03T11:05:00Z", "203.0.*.*", "https://id.example.com/account/devices"), MOSCOW);
        assertEquals(List.of("Устройство: Chrome · macOS", "Когда: 3 декабря 2026, 14:05 (Europe/Moscow)", "Сеть: 203.0.*.*"), full);

        List<String> bare = NewDeviceNoticeRules.details(messages, RU,
            notice(null, "2026-12-03T11:05:00Z", null, "https://id.example.com/account/devices"), MOSCOW);
        assertEquals(List.of("Устройство: не удалось определить", "Когда: 3 декабря 2026, 14:05 (Europe/Moscow)"), bare);
    }

    @Test
    void sms_shortWithLinkAndNoExactIp() {
        String text = NewDeviceNoticeRules.sms(messagesRu(), RU, "Магазин",
            notice("Chrome · macOS", "2026-12-03T11:05:00Z", "203.0.*.*", "https://id.example.com/account/devices"), MOSCOW);
        assertEquals("В Магазин вход с нового устройства: Chrome · macOS, 3 декабря 2026, 14:05 (Europe/Moscow). "
            + "Не вы? Закройте сессию и смените пароль: https://id.example.com/account/devices", text);
        assertFalse(text.contains("203.0"));
    }
}
