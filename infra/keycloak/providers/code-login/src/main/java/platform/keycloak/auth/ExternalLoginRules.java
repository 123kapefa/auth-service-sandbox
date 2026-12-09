package platform.keycloak.auth;

import java.util.regex.Pattern;

/**
 * Правила настройки внешнего входа из админки (платформа 18.1, ADR 0037): проверка Client ID и секрета и подсказка о секрете для экрана. Без Keycloak: так правила проверяются
 * быстрыми тестами. Плагин — последняя линия: сервис входа проверяет то же, но верить нужно этой проверке.
 */
final class ExternalLoginRules {

    /** Роль realm: ею служебная учётка сервиса входа настраивает внешний вход (как manage-apps, manage-branding и manage-sign-in). */
    static final String MANAGE_ROLE = "manage-external-login";

    static final int MAX_CLIENT_ID = 100;
    static final int MIN_SECRET = 16;
    static final int MAX_SECRET = 200;
    /** Сколько последних знаков секрета видит админ: чтобы сверить с кабинетом провайдера (при минимальной длине секрета это не больше четверти). */
    static final int SECRET_HINT = 4;

    /** Идентификатор приложения у провайдера: буквы, цифры, точка, дефис, подчёркивание. */
    private static final Pattern CLIENT_ID = Pattern.compile("^[A-Za-z0-9._-]+$");
    /** Секрет: печатные знаки ASCII без пробелов (пробел и перевод строки ломают заголовки и тело запроса к провайдеру). */
    private static final Pattern SECRET = Pattern.compile("^[\\x21-\\x7E]+$");

    private ExternalLoginRules() {
    }

    /** Пустое поле формы — «не менять»: null и пустая строка (или одни пробелы) значат одно и то же. */
    static String blankToNull(String value) {
        return value == null || value.isBlank() ? null : value;
    }

    static AppRules.Checked<String> clientId(String value) {
        String trimmed = value == null ? "" : value.trim();
        if (trimmed.isEmpty() || trimmed.length() > MAX_CLIENT_ID || !CLIENT_ID.matcher(trimmed).matches()) {
            return AppRules.Checked.error("clientId", "Client ID — до " + MAX_CLIENT_ID + " знаков: латинские буквы, цифры, точка, дефис и подчёркивание.");
        }
        return AppRules.Checked.of(trimmed);
    }

    /** Секрет не обрезается и не меняется: пробелы по краям — ошибка (вставка с лишним переводом строки), а не молчаливая правка. */
    static AppRules.Checked<String> clientSecret(String value) {
        // «${» Keycloak разворачивает как ссылку на хранилище секретов (vault): в ключе стороннего провайдера её быть не должно.
        if (value == null || value.length() < MIN_SECRET || value.length() > MAX_SECRET || !SECRET.matcher(value).matches() || value.contains("${")) {
            return AppRules.Checked.error("clientSecret", "Секрет — от " + MIN_SECRET + " до " + MAX_SECRET + " знаков без пробелов и управляющих символов.");
        }
        return AppRules.Checked.of(value);
    }

    /**
     * Подсказка для экрана — только если она относится к нынешнему секрету: секрет могли сменить скриптом или консолью Keycloak, тогда сохранённая подсказка устарела.
     * Проверка без хранения чего-либо ещё о секрете: нынешний секрет должен кончаться на сохранённые знаки.
     */
    static String currentHint(String secret, String storedHint) {
        return secret != null && storedHint != null && storedHint.length() == SECRET_HINT && secret.endsWith(storedHint) ? storedHint : null;
    }

    /** Последние знаки секрета для экрана. */
    static String secretHint(String secret) {
        return secret == null || secret.length() < MIN_SECRET ? null : secret.substring(secret.length() - SECRET_HINT);
    }
}
