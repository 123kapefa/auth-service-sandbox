package platform.keycloak.auth;

import java.util.Optional;

/**
 * Привязка внешнего входа (Яндекс ID, Госуслуги) к существующей учётной записи: чем человек подтверждает, что она его
 * (17.4). Правила — без Keycloak.
 * <ul>
 *   <li>Есть пароль, которым можно войти, — только пароль (как всегда): код его не заменяет и не дополняет.</li>
 *   <li>Пароля нет (вход только по коду) или вход по паролю выключен — код на подтверждённую почту или номер ЭТОЙ учётной
 *       записи. Данные из профиля внешнего сервиса не участвуют вообще: адрес берётся только из аккаунта, который
 *       нашёл Keycloak, — иначе Яндекс или Госуслуги (или тот, кто управляет их аккаунтом) направили бы код себе.</li>
 * </ul>
 */
final class LinkConfirmRules {

    /** Чем подтверждают привязку. */
    enum Mode { PASSWORD, CODE }

    private LinkConfirmRules() {
    }

    /**
     * Способ, запомненный в сессии входа, или пусто, если записи нет или она незнакомая (сессия от другой версии
     * плагина, порча): тогда способ определяется заново по правилам mode — без исключения и без отказа человеку.
     */
    static Optional<Mode> noted(String noted) {
        if (noted == null) {
            return Optional.empty();
        }
        for (Mode mode : Mode.values()) {
            if (mode.name().equals(noted)) {
                return Optional.of(mode);
            }
        }
        return Optional.empty();
    }

    /**
     * @param hasPassword у аккаунта задан пароль
     * @param passwordOff входить по паролю нельзя: человек выключил его у себя или проект — в проекте
     */
    static Mode mode(boolean hasPassword, boolean passwordOff) {
        return hasPassword && !passwordOff ? Mode.PASSWORD : Mode.CODE;
    }

    /**
     * Куда слать код: подтверждённая почта аккаунта (бесплатно), иначе его номер. Непроверенная почта не годится: её мог
     * вписать тот, кто завёл аккаунт на чужой адрес. Канал, на который выключен вход по коду (человеком или проектом),
     * пропускается. Пусто — подтвердить нечем: привязать вход нельзя.
     *
     * @param email         почта аккаунта; null или пусто — нет
     * @param emailVerified почта подтверждена
     * @param phone         номер аккаунта цифрами (логин-номер или атрибут phone); null — нет
     */
    static Optional<CodeTarget> target(String email, boolean emailVerified, String phone, boolean emailCodeOff, boolean phoneCodeOff) {
        if (!emailCodeOff && emailVerified && email != null && !email.isBlank()) {
            Optional<CodeTarget> byEmail = CodeTarget.parse(email).filter(target -> target.channel() == CodeTarget.Channel.EMAIL);
            if (byEmail.isPresent()) {
                return byEmail;
            }
        }
        if (!phoneCodeOff && phone != null && !phone.isBlank()) {
            return PhoneNormalizer.toLogin(phone).map(login -> new CodeTarget(CodeTarget.Channel.SMS, login));
        }
        return Optional.empty();
    }
}
