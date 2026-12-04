package platform.keycloak.auth;

import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/**
 * Поле номера проекта в админке («Вход и коды»): страна по умолчанию. Хранится в атрибуте realm platform.phone.default-country
 * (ISO, RU по умолчанию). Разрешённые страны — не отдельная настройка, а список стран кодов (platform.codes.countries, CodeSettings):
 * в страну, куда код не уйдёт, номер не сменить, и поле номера не предлагает её. Здесь — значения и проверка, без Keycloak
 * (ресурс — PhoneSettingsResource).
 */
public final class PhoneSettings {

    public static final String ATTRIBUTE_DEFAULT_COUNTRY = "platform.phone.default-country";

    private PhoneSettings() {
    }

    /** Что меняет админ. */
    public static final class Representation {
        public String defaultCountry;
    }

    /** Ошибка проверки по-русски или null — всё верно. */
    public static String validate(Representation settings) {
        if (settings == null || settings.defaultCountry == null || settings.defaultCountry.isBlank()) {
            return "Укажите страну по умолчанию.";
        }
        if (PhoneCountries.byIso(settings.defaultCountry).isEmpty()) {
            return "Неизвестная страна: " + settings.defaultCountry + ".";
        }
        return null;
    }

    /** Сохранённая страна проекта (RU, если не выбрана или в атрибуте мусор). */
    public static String chosen(String attribute) {
        return attribute != null && PhoneCountries.byIso(attribute).isPresent() ? attribute : PhoneCountries.DEFAULT_ISO;
    }

    /** Ответ админке: выбранная страна, страны, которые принимает проект, и вся таблица. */
    public static Map<String, Object> adminView(String attribute, List<String> codeCountries) {
        Map<String, Object> view = new LinkedHashMap<>();
        view.put("defaultCountry", chosen(attribute));
        view.put("countries", PhoneCountries.allowed(codeCountries).stream().map(PhoneSettings::item).toList());
        view.put("catalog", PhoneCountries.ALL.stream().map(PhoneSettings::item).toList());
        return view;
    }

    /** Для страницы входа (в ответе platform-branding): страна по умолчанию, которая действует, и разрешённые страны. */
    public static Map<String, Object> pageView(String attribute, List<String> codeCountries) {
        List<PhoneCountries.Country> allowed = PhoneCountries.allowed(codeCountries);
        Map<String, Object> view = new LinkedHashMap<>();
        view.put("defaultCountry", PhoneCountries.effectiveDefault(chosen(attribute), allowed).iso());
        view.put("countries", allowed.stream().map(PhoneCountries.Country::iso).toList());
        return view;
    }

    private static Map<String, Object> item(PhoneCountries.Country country) {
        Map<String, Object> item = new LinkedHashMap<>();
        item.put("code", country.iso());
        item.put("name", country.name());
        item.put("dial", country.dial());
        return item;
    }
}
