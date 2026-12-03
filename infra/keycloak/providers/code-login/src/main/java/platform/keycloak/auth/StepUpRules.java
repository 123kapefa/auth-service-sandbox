package platform.keycloak.auth;

import java.util.List;
import java.util.Locale;

/**
 * Уровни подтверждения действия (17.5, ADR 0031), без Keycloak. У права приложения два атрибута роли клиента: stepUp —
 * минимум, который объявил код приложения, и stepUpAdmin — усиление админом проекта. Итог — максимум из двух; в токен
 * (claim step_up) попадают только права с уровнем выше none.
 */
final class StepUpRules {

    static final String NONE = "none";
    /** Повторный вход не старше N минут. */
    static final String RECENT = "recent";
    /** То же и второй фактор в этом входе. */
    static final String SECOND_FACTOR = "second-factor";

    /** Атрибут роли-права: минимум из кода приложения. */
    static final String ATTRIBUTE_CODE = "stepUp";
    /** Атрибут роли-права: усиление админом проекта. */
    static final String ATTRIBUTE_ADMIN = "stepUpAdmin";

    private static final List<String> ORDER = List.of(NONE, RECENT, SECOND_FACTOR);

    private StepUpRules() {
    }

    /** Неизвестное или пустое значение — none: чужой мусор в атрибуте защиту не включает и не ломает токен. */
    static String normalize(String level) {
        if (level == null) {
            return NONE;
        }
        String value = level.trim().toLowerCase(Locale.ROOT);
        return ORDER.contains(value) ? value : NONE;
    }

    static int rank(String level) {
        return ORDER.indexOf(normalize(level));
    }

    /** Строже из двух уровней. */
    static String max(String first, String second) {
        return rank(first) >= rank(second) ? normalize(first) : normalize(second);
    }

    static String effective(String code, String admin) {
        return max(code, admin);
    }
}
