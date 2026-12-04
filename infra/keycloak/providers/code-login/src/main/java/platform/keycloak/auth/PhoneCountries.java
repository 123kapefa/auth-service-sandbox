package platform.keycloak.auth;

import java.util.List;
import java.util.Optional;
import java.util.stream.Collectors;

/**
 * Таблица стран поля номера: одна из трёх копий (тема входа — login-theme/src/login/lib/countries.ts, сервис —
 * PhoneCountries.cs); отпечаток {@link #fingerprint()} одинаков во всех трёх — это проверяют тесты каждой.
 * Здесь нужна для проверки длины номера при смене и для ответа настроек; вход по номерам любых стран от таблицы не зависит.
 */
public final class PhoneCountries {

    /**
     * @param iso   код страны ISO 3166-1 alpha-2
     * @param name  название по-русски
     * @param dial  код набора без «+»
     * @param min   наименьшая длина национальной части (цифры без кода страны и ведущего 8)
     * @param max   наибольшая длина
     * @param mask  маска: «#» — цифра, остальное — как есть
     * @param trunk ведущие 7 и 8 в начале национальной части отбрасываются (привычка «8 999…»)
     */
    public record Country(String iso, String name, String dial, int min, int max, String mask, boolean trunk) {
    }

    /** Страна по умолчанию, пока проект не выбрал другую. */
    public static final String DEFAULT_ISO = "RU";

    public static final List<Country> ALL = List.of(
        new Country("RU", "Россия", "7", 10, 10, "(###) ###-##-##", true),
        new Country("BY", "Беларусь", "375", 9, 9, "(##) ###-##-##", false),
        new Country("KZ", "Казахстан", "7", 10, 10, "(###) ###-##-##", true),
        new Country("UA", "Украина", "380", 9, 9, "(##) ###-##-##", false),
        new Country("AM", "Армения", "374", 8, 8, "(##) ###-###", false),
        new Country("UZ", "Узбекистан", "998", 9, 9, "(##) ###-##-##", false),
        new Country("GE", "Грузия", "995", 9, 9, "(###) ##-##-##", false),
        new Country("AZ", "Азербайджан", "994", 9, 9, "(##) ###-##-##", false),
        new Country("KG", "Киргизия", "996", 9, 9, "(###) ###-###", false),
        new Country("MD", "Молдова", "373", 8, 8, "(##) ###-###", false),
        new Country("TR", "Турция", "90", 10, 10, "(###) ###-##-##", false),
        new Country("AE", "ОАЭ", "971", 9, 9, "(##) ###-####", false),
        new Country("DE", "Германия", "49", 10, 11, "(###) ####-####", false),
        new Country("US", "США", "1", 10, 10, "(###) ###-####", false));

    private PhoneCountries() {
    }

    public static Optional<Country> byIso(String iso) {
        return ALL.stream().filter(country -> country.iso().equals(iso)).findFirst();
    }

    /** Страна номера по началу цифр (коды набора не начинаются друг с друга; у «7» — первая, Россия) или пусто. */
    public static Optional<Country> byNumber(String digits) {
        return ALL.stream().filter(country -> digits.startsWith(country.dial())).findFirst();
    }

    /**
     * Длина национальной части подходит стране номера. Номер страны вне таблицы здесь не проверяется (общие границы
     * E.164 держит PhoneNormalizer): входить по таким номерам можно и сейчас. У «7» Россия и Казахстан делят и код, и длину.
     */
    public static boolean lengthFits(String digits) {
        Optional<Country> country = byNumber(digits);
        if (country.isEmpty()) {
            return true;
        }
        int national = digits.length() - country.get().dial().length();
        return national >= country.get().min() && national <= country.get().max();
    }

    /**
     * Страны, номера которых проект принимает: те, чей код набора совпадает с началом кода из списка стран кодов
     * (platform.codes.countries) или наоборот — как CodeLimits.countryAllowed. Список кодов без единой страны таблицы
     * (или пустой) — вся таблица: поле остаётся рабочим.
     */
    public static List<Country> allowed(List<String> codeCountries) {
        List<Country> allowed = ALL.stream()
            .filter(country -> codeCountries.stream()
                .anyMatch(code -> country.dial().startsWith(code) || code.startsWith(country.dial())))
            .toList();
        return allowed.isEmpty() ? ALL : allowed;
    }

    /** Страна по умолчанию, которая действует: выбранная проектом, если она разрешена, иначе первая разрешённая. */
    public static Country effectiveDefault(String chosenIso, List<Country> allowed) {
        return allowed.stream().filter(country -> country.iso().equals(chosenIso)).findFirst().orElse(allowed.get(0));
    }

    /** Вся таблица одной строкой: сверяется тестами трёх копий. */
    public static String fingerprint() {
        return ALL.stream()
            .map(country -> String.join("|", country.iso(), country.name(), country.dial(),
                country.min() + "-" + country.max(), country.mask(), country.trunk() ? "trunk" : "-"))
            .collect(Collectors.joining(";"));
    }
}
