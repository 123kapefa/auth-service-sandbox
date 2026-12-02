package platform.keycloak.auth;

/**
 * Персональные данные в логах (152-ФЗ): номер, почта и логин в журнал Keycloak попадают только замаскированными.
 * Где человек известен — пишем id пользователя, а не логин. Коды, секреты и токены в лог не пишем вовсе.
 */
final class PersonalData {

    private static final String DOTS = "••••••";

    private PersonalData() {
    }

    /** Номер в любом виде: +7 и последние 4 цифры (+7••••••3456); короткий или без цифр — только маска. */
    static String maskPhone(String phone) {
        if (phone == null) {
            return "";
        }
        String digits = phone.replaceAll("\\D", "");
        if (digits.length() < 8) {
            return DOTS;
        }
        String prefix = digits.length() == 11 && digits.charAt(0) == '7' ? "+7" : "+";
        // Короткие номера (8–9 цифр) — только 2 последние: 4 из 8 — это половина номера.
        int visible = digits.length() < 10 ? 2 : 4;
        return prefix + DOTS + digits.substring(digits.length() - visible);
    }

    /** Почта: первая буква и домен (i•••@example.com); без домена — только маска. */
    static String maskEmail(String email) {
        if (email == null) {
            return "";
        }
        int at = email.lastIndexOf('@');
        if (at < 1) {
            return DOTS;
        }
        return email.charAt(0) + "•••" + email.substring(at);
    }

    /** Логин (у нас это номер или почта): по правилам номера или почты, всё остальное — только маска. */
    static String maskLogin(String login) {
        if (login == null) {
            return "";
        }
        if (login.indexOf('@') > 0) {
            return maskEmail(login);
        }
        String stripped = login.replaceAll("[\\s()+-]", "");
        return stripped.matches("\\d{8,}") ? maskPhone(stripped) : DOTS;
    }

    /** Тип ошибки без текста: в сообщениях исключений бывают адрес получателя и ответ провайдера. */
    static String errorType(Throwable e) {
        return e == null ? "" : e.getClass().getSimpleName();
    }
}
