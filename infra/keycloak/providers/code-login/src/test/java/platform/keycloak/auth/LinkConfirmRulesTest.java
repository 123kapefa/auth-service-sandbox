package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.Optional;

import org.junit.jupiter.api.Test;

/** 17.4: кому при привязке внешнего входа — пароль, кому — код, и куда код уходит. */
class LinkConfirmRulesTest {

    private static final CodeTarget EMAIL = new CodeTarget(CodeTarget.Channel.EMAIL, "anna@sandbox.test");
    private static final CodeTarget PHONE = new CodeTarget(CodeTarget.Channel.SMS, "79990000001");

    @Test
    void passwordThatWorks_staysPassword() {
        assertEquals(LinkConfirmRules.Mode.PASSWORD, LinkConfirmRules.mode(true, false));
    }

    @Test
    void noPassword_codeInstead() {
        assertEquals(LinkConfirmRules.Mode.CODE, LinkConfirmRules.mode(false, false));
        assertEquals(LinkConfirmRules.Mode.CODE, LinkConfirmRules.mode(false, true));
    }

    @Test
    void passwordSignInOff_codeInstead() {
        assertEquals(LinkConfirmRules.Mode.CODE, LinkConfirmRules.mode(true, true));
    }

    @Test
    void verifiedEmail_beforePhone() {
        assertEquals(Optional.of(EMAIL), LinkConfirmRules.target("Anna@Sandbox.test", true, "79990000001", false, false));
    }

    @Test
    void unverifiedEmail_isNeverATarget_phoneIsUsed() {
        // Почту мог вписать тот, кто завёл аккаунт на чужой адрес: код на неё привязку чужого аккаунта подтвердил бы чужому.
        assertEquals(Optional.of(PHONE), LinkConfirmRules.target("anna@sandbox.test", false, "+7 (999) 000-00-01", false, false));
        assertTrue(LinkConfirmRules.target("anna@sandbox.test", false, null, false, false).isEmpty());
    }

    @Test
    void phoneOnly_phone() {
        assertEquals(Optional.of(PHONE), LinkConfirmRules.target(null, false, "79990000001", false, false));
        assertEquals(Optional.of(PHONE), LinkConfirmRules.target("", true, "79990000001", false, false));
    }

    @Test
    void channelWithCodeOff_isSkipped() {
        assertEquals(Optional.of(PHONE), LinkConfirmRules.target("anna@sandbox.test", true, "79990000001", true, false));
        assertEquals(Optional.of(EMAIL), LinkConfirmRules.target("anna@sandbox.test", true, "79990000001", false, true));
        assertTrue(LinkConfirmRules.target("anna@sandbox.test", true, "79990000001", true, true).isEmpty());
    }

    @Test
    void noChannel_noTarget() {
        assertTrue(LinkConfirmRules.target(null, false, null, false, false).isEmpty());
        assertTrue(LinkConfirmRules.target("  ", true, "  ", false, false).isEmpty());
    }

    @Test
    void garbageInAccount_isNotATarget() {
        assertTrue(LinkConfirmRules.target("не-почта", true, "yandex-1130000003", false, false).isEmpty());
    }

    @Test
    void notedMode_knownIsKept_unknownIsIgnored() {
        assertEquals(Optional.of(LinkConfirmRules.Mode.PASSWORD), LinkConfirmRules.noted("PASSWORD"));
        assertEquals(Optional.of(LinkConfirmRules.Mode.CODE), LinkConfirmRules.noted("CODE"));
        // Незнакомая или пустая заметка — не исключение: способ определят заново по правилам mode.
        assertTrue(LinkConfirmRules.noted("SMS").isEmpty());
        assertTrue(LinkConfirmRules.noted("code").isEmpty());
        assertTrue(LinkConfirmRules.noted("").isEmpty());
        assertTrue(LinkConfirmRules.noted(null).isEmpty());
    }

    @Test
    void providerNames_onlyKnownServices() {
        assertEquals("platformSignInProviderYandex", ExternalProviders.messageKey("yandex"));
        assertEquals("platformSignInProviderEsia", ExternalProviders.messageKey("esia"));
        assertEquals(null, ExternalProviders.messageKey("evil"));
        assertEquals(null, ExternalProviders.messageKey(null));
        assertEquals("esia", ExternalProviders.knownAlias("esia"));
        // Неизвестный alias на экран не попадает: тема напишет «внешний сервис».
        assertEquals("", ExternalProviders.knownAlias("<b>x</b>"));
    }

    @Test
    void linkedNotice_isKnownEventWithProvider() {
        AccountNoticeResource.Notice notice = new AccountNoticeResource.Notice();
        notice.event = AccountNoticeResource.LINKED;
        notice.method = "yandex";
        assertTrue(AccountNoticeResource.EVENTS.contains("linked"));
        assertTrue(AccountNoticeResource.validMethod(notice, false));
        notice.method = null;
        assertEquals(false, AccountNoticeResource.validMethod(notice, false));
    }
}
