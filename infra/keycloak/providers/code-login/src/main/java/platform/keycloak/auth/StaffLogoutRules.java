package platform.keycloak.auth;

import java.util.List;
import java.util.Map;

/**
 * Правила приёма back-channel logout от входа сотрудников (realm staff, 19.2, ADR 0039): обычный OIDC-провайдер Keycloak такой токен не принимает (проверено в 19.1), поэтому
 * принимает плагин проекта. Токен — стандартный logout_token (OIDC Back-Channel Logout 1.0). Без Keycloak: так правила проверяются быстрыми тестами.
 * Подпись проверяет вызывающий (ключами провайдера); здесь — содержимое.
 */
final class StaffLogoutRules {

    /** Псевдоним OIDC-провайдера проекта, за которым вход сотрудников. */
    static final String ALIAS = "staff";

    static final String EVENT = "http://schemas.openid.net/event/backchannel-logout";
    /** Допуск по времени выпуска токена: старый logout_token нельзя «проиграть» заново. */
    static final long MAX_AGE_SECONDS = 120;
    static final long MAX_FUTURE_SECONDS = 60;

    private StaffLogoutRules() {
    }

    /** Проверка claims: null — подходит, иначе причина отказа (в журнал, не в ответ). */
    static String reject(Map<String, Object> claims, String issuer, String clientId, long nowSeconds) {
        if (issuer == null || issuer.isBlank() || clientId == null || clientId.isBlank()) {
            return "провайдер staff настроен не полностью (нет issuer или clientId)";
        }
        if (!issuer.equals(claims.get("iss"))) {
            return "чужой издатель";
        }
        if (!hasAudience(claims.get("aud"), clientId)) {
            return "токен выпущен не для этого проекта";
        }
        if (!(claims.get("events") instanceof Map<?, ?> events) || !events.containsKey(EVENT)) {
            return "нет события back-channel logout";
        }
        if (claims.containsKey("nonce")) {
            return "в logout_token не должно быть nonce";
        }
        if (!(claims.get("sub") instanceof String sub) || sub.isBlank()) {
            // sid без sub у нас не годится: сессии проекта ищутся по человеку.
            return "нет sub";
        }
        if (!(claims.get("iat") instanceof Number iat) || iat.longValue() < nowSeconds - MAX_AGE_SECONDS || iat.longValue() > nowSeconds + MAX_FUTURE_SECONDS) {
            return "токен устарел или выпущен «из будущего»";
        }
        return null;
    }

    /** Что закрыть в проекте после выхода из входа сотрудников (20.2). */
    enum Scope {
        /** У рабочего аккаунта в staff не осталось живых сессий (блокировка, «выйти везде», единственное устройство) или состояние неизвестно: все сессии проекта и отзыв токенов. */
        ALL,
        /** Остались другие сессии в staff (человек вышел на одном устройстве): только сессии проекта, чьей сессии в staff уже нет. */
        DEAD_LINKS
    }

    /**
     * Решение по состоянию staff, а не по содержимому logout_token: Keycloak шлёт сообщение во время закрытия сессий, до конца своей транзакции, и по самому сообщению «выйти везде»
     * от выхода одной сессии не отличить (на сервере: две сессии — одно сообщение, а поле «токены до этого момента» ещё не видно). Поэтому плагин смотрит на staff позже, когда всё завершено.
     * Любая неопределённость — {@link Scope#ALL}: лучше закрыть лишнее, чем оставить живую сессию заблокированного.
     *
     * @param staffUserFound      рабочий аккаунт найден в staff
     * @param liveStaffSessions   сколько у него живых сессий в staff (без «выходящих»)
     */
    static Scope scope(boolean staffUserFound, long liveStaffSessions) {
        return staffUserFound && liveStaffSessions > 0 ? Scope.DEAD_LINKS : Scope.ALL;
    }

    /**
     * Сессию проекта надо закрыть при {@link Scope#DEAD_LINKS}: она получена из сессии входа сотрудников, и той сессии больше нет. Keycloak пишет у сессии проекта «алиас провайдера.идентификатор
     * сессии у провайдера». Сессия без такой связи (пароль или код на публичной странице проекта) в этом режиме остаётся.
     *
     * @param staffSessionAlive есть ли ещё живая сессия staff с этим идентификатором
     */
    static boolean closeWhenDeadLink(String brokerSessionId, java.util.function.Predicate<String> staffSessionAlive) {
        String prefix = ALIAS + ".";
        if (brokerSessionId == null || !brokerSessionId.startsWith(prefix) || brokerSessionId.length() == prefix.length()) {
            return false;
        }
        return !staffSessionAlive.test(brokerSessionId.substring(prefix.length()));
    }

    private static boolean hasAudience(Object aud, String clientId) {
        if (aud instanceof String single) {
            return single.equals(clientId);
        }
        return aud instanceof List<?> list && list.contains(clientId);
    }
}
