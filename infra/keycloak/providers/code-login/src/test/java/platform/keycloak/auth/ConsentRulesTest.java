package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.Map;

import org.junit.jupiter.api.Test;

class ConsentRulesTest {

    private static final String URL = "https://example.com/privacy";

    private static ConsentRules.Settings on(String version, String url) {
        return new ConsentRules.Settings(true, version, url, "");
    }

    @Test
    void realmWithoutAttributes_consentOff() {
        ConsentRules.Settings settings = ConsentRules.read(Map.<String, String>of()::get);

        assertFalse(settings.enabled());
        assertEquals("", settings.version());
        assertFalse(ConsentRules.shouldAsk(settings, null));
    }

    @Test
    void readsRealmAttributes() {
        Map<String, String> attributes = Map.of(ConsentRules.ENABLED, "true", ConsentRules.VERSION, " 2026-12-01 ",
            ConsentRules.URL, URL, ConsentRules.TEXT, "Текст");

        assertEquals(new ConsentRules.Settings(true, "2026-12-01", URL, "Текст"), ConsentRules.read(attributes::get));
    }

    @Test
    void noConsentYet_asked() {
        assertTrue(ConsentRules.shouldAsk(on("2026-12-01", URL), null));
    }

    @Test
    void consentWithCurrentVersion_notAsked() {
        assertFalse(ConsentRules.shouldAsk(on("2026-12-01", URL), "2026-12-01"));
    }

    @Test
    void versionChanged_askedAgain() {
        assertTrue(ConsentRules.shouldAsk(on("2027-01-15", URL), "2026-12-01"));
    }

    @Test
    void consentSwitchedOff_notAskedEvenWithoutConsent() {
        assertFalse(ConsentRules.shouldAsk(new ConsentRules.Settings(false, "2026-12-01", URL, ""), null));
    }

    @Test
    void brokenSettings_notAsked_peopleCanStillSignIn() {
        assertFalse(ConsentRules.shouldAsk(on("", URL), null));
        assertFalse(ConsentRules.shouldAsk(on("2026-12-01", ""), null));
        assertFalse(ConsentRules.shouldAsk(on("2026-12-01", "http://example.com/privacy"), null));
    }

    @Test
    void validSettings_noError() {
        assertNull(ConsentRules.validate(new ConsentRules.Settings(true, "2026-12-01", URL, "Короткий текст")));
        assertNull(ConsentRules.validate(new ConsentRules.Settings(false, "", "", "")));
    }

    @Test
    void enabledNeedsVersionAndUrl() {
        assertNotNull(ConsentRules.validate(on("", URL)));
        assertNotNull(ConsentRules.validate(on("2026-12-01", "")));
    }

    @Test
    void disabledMayBeEmptyButFilledValuesAreChecked() {
        assertNotNull(ConsentRules.validate(new ConsentRules.Settings(false, "", "http://example.com", "")));
        assertNotNull(ConsentRules.validate(new ConsentRules.Settings(false, "v".repeat(65), "", "")));
    }

    @Test
    void urlOnlyHttpsWithHost() {
        assertTrue(ConsentRules.httpsUrl("https://example.com/doc?a=1#b"));
        assertTrue(ConsentRules.httpsUrl("HTTPS://example.com"));
        assertFalse(ConsentRules.httpsUrl("http://example.com"));
        assertFalse(ConsentRules.httpsUrl("javascript:alert(1)"));
        assertFalse(ConsentRules.httpsUrl("//example.com"));
        assertFalse(ConsentRules.httpsUrl("https://"));
        assertFalse(ConsentRules.httpsUrl("https:///path"));
        assertFalse(ConsentRules.httpsUrl("https://exa mple.com"));
        assertFalse(ConsentRules.httpsUrl("https://example.com/\n"));
    }

    @Test
    void lengthLimits() {
        assertNull(ConsentRules.validate(new ConsentRules.Settings(true, "v".repeat(64), URL, "т".repeat(2000))));
        assertNotNull(ConsentRules.validate(new ConsentRules.Settings(true, "v".repeat(65), URL, "")));
        assertNotNull(ConsentRules.validate(new ConsentRules.Settings(true, "1", URL, "т".repeat(2001))));
        assertNotNull(ConsentRules.validate(new ConsentRules.Settings(true, "1", "https://example.com/" + "a".repeat(2000), "")));
    }
}
