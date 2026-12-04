package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;

import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;

class PhoneSettingsTest {

    private static PhoneSettings.Representation settings(String country) {
        PhoneSettings.Representation settings = new PhoneSettings.Representation();
        settings.defaultCountry = country;
        return settings;
    }

    @Test
    void knownCountry_valid() {
        assertNull(PhoneSettings.validate(settings("BY")));
    }

    @Test
    void unknownEmptyOrMissing_rejected() {
        assertNotNull(PhoneSettings.validate(settings("XX")));
        assertNotNull(PhoneSettings.validate(settings("ru"))); // регистр — как в таблице
        assertNotNull(PhoneSettings.validate(settings("")));
        assertNotNull(PhoneSettings.validate(settings(null)));
        assertNotNull(PhoneSettings.validate(null));
    }

    @Test
    void chosen_defaultsToRussia_garbageIgnored() {
        assertEquals("RU", PhoneSettings.chosen(null));
        assertEquals("RU", PhoneSettings.chosen("???"));
        assertEquals("KZ", PhoneSettings.chosen("KZ"));
    }

    @Test
    void pageView_defaultCountryIsAllowedOne() {
        // По умолчанию коды — только «7»: Россия и Казахстан, страна по умолчанию — Россия.
        assertEquals(Map.of("defaultCountry", "RU", "countries", List.of("RU", "KZ")),
            PhoneSettings.pageView(null, List.of("7")));
        // Выбранная Беларусь не входит в страны кодов — берётся первая из разрешённых.
        assertEquals("RU", PhoneSettings.pageView("BY", List.of("7")).get("defaultCountry"));
        assertEquals("BY", PhoneSettings.pageView("BY", List.of("7", "375")).get("defaultCountry"));
    }

    @Test
    void adminView_hasChosenAllowedAndCatalog() {
        Map<String, Object> view = PhoneSettings.adminView("BY", List.of("7"));
        assertEquals("BY", view.get("defaultCountry")); // что выбрали — то и показываем, даже если не разрешена
        assertEquals(2, ((List<?>) view.get("countries")).size());
        assertEquals(PhoneCountries.ALL.size(), ((List<?>) view.get("catalog")).size());
        assertEquals(Map.of("code", "RU", "name", "Россия", "dial", "7"), ((List<?>) view.get("countries")).get(0));
    }
}
