package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.List;

import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;

class PhoneCountriesTest {

    /** Та же строка — в PhoneCountriesTests.cs сервиса и countries.test.ts темы: таблицы не должны разойтись. */
    static final String FINGERPRINT = "RU|Россия|7|10-10|(###) ###-##-##|trunk;BY|Беларусь|375|9-9|(##) ###-##-##|-;"
        + "KZ|Казахстан|7|10-10|(###) ###-##-##|trunk;UA|Украина|380|9-9|(##) ###-##-##|-;"
        + "AM|Армения|374|8-8|(##) ###-###|-;UZ|Узбекистан|998|9-9|(##) ###-##-##|-;"
        + "GE|Грузия|995|9-9|(###) ##-##-##|-;AZ|Азербайджан|994|9-9|(##) ###-##-##|-;"
        + "KG|Киргизия|996|9-9|(###) ###-###|-;MD|Молдова|373|8-8|(##) ###-###|-;"
        + "TR|Турция|90|10-10|(###) ###-##-##|-;AE|ОАЭ|971|9-9|(##) ###-####|-;"
        + "DE|Германия|49|10-11|(###) ####-####|-;US|США|1|10-10|(###) ###-####|-";

    @Test
    void table_matchesTheOtherCopies() {
        assertEquals(FINGERPRINT, PhoneCountries.fingerprint());
    }

    @Test
    void dialCodes_doNotStartWithEachOther_exceptSharedSeven() {
        for (PhoneCountries.Country a : PhoneCountries.ALL) {
            for (PhoneCountries.Country b : PhoneCountries.ALL) {
                if (a != b && !a.dial().equals(b.dial())) {
                    assertFalse(a.dial().startsWith(b.dial()), a.iso() + " и " + b.iso());
                }
            }
            // маска вмещает самую длинную национальную часть
            assertEquals(a.max(), a.mask().chars().filter(symbol -> symbol == '#').count(), a.iso());
        }
    }

    @ParameterizedTest(name = "{0} → {1}")
    @CsvSource({
        "79990000001, RU",
        "375291234567, BY",
        "380501234567, UA",
        "905551234567, TR",
        "4915112345678, DE",
        "12025550123, US",
    })
    void byNumber_findsCountry(String digits, String iso) {
        assertEquals(iso, PhoneCountries.byNumber(digits).orElseThrow().iso());
    }

    @Test
    void lengthFits_byCountry_andUnknownCountryPasses() {
        assertTrue(PhoneCountries.lengthFits("79990000001"));
        assertFalse(PhoneCountries.lengthFits("7999000000"));
        assertFalse(PhoneCountries.lengthFits("799900000012"));
        assertTrue(PhoneCountries.lengthFits("375291234567"));
        assertFalse(PhoneCountries.lengthFits("37529123456"));
        assertTrue(PhoneCountries.lengthFits("4915112345678")); // 11 цифр после 49
        assertTrue(PhoneCountries.lengthFits("442079460958")); // Великобритании нет в таблице — не проверяется
    }

    @Test
    void allowed_followsCodeCountries_emptyOrUnknownMeansWholeTable() {
        assertEquals(List.of("RU", "KZ"), isoOf(PhoneCountries.allowed(List.of("7"))));
        assertEquals(List.of("RU", "BY", "KZ"), isoOf(PhoneCountries.allowed(List.of("7", "375"))));
        assertEquals(List.of("BY", "UA", "AM", "MD"), isoOf(PhoneCountries.allowed(List.of("375", "380", "374", "373"))));
        // код — начало кода набора: «37» — Беларусь, Армения и Молдова, «38» — Украина, «99» — Узбекистан, Грузия, Азербайджан, Киргизия
        assertEquals(List.of("BY", "UA", "AM", "UZ", "GE", "AZ", "KG", "MD", "AE"),
            isoOf(PhoneCountries.allowed(List.of("37", "38", "99", "971"))));
        assertEquals(PhoneCountries.ALL, PhoneCountries.allowed(List.of("44")));
        assertEquals(PhoneCountries.ALL, PhoneCountries.allowed(List.of()));
    }

    @Test
    void effectiveDefault_chosenIfAllowed_otherwiseFirstAllowed() {
        List<PhoneCountries.Country> allowed = PhoneCountries.allowed(List.of("375", "380"));
        assertEquals("UA", PhoneCountries.effectiveDefault("UA", allowed).iso());
        assertEquals("BY", PhoneCountries.effectiveDefault("RU", allowed).iso());
    }

    private static List<String> isoOf(List<PhoneCountries.Country> countries) {
        return countries.stream().map(PhoneCountries.Country::iso).toList();
    }
}
