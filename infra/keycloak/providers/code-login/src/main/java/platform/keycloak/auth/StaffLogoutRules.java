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

    private static boolean hasAudience(Object aud, String clientId) {
        if (aud instanceof String single) {
            return single.equals(clientId);
        }
        return aud instanceof List<?> list && list.contains(clientId);
    }
}
