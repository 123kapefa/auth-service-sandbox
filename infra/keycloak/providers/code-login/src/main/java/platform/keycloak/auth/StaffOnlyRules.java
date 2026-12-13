package platform.keycloak.auth;

import java.util.List;
import java.util.function.Function;

/**
 * «Права управления — только у рабочих аккаунтов» (19.5, ADR 0039). Realm проекта, связанный со входом сотрудников (scripts/project/link-staff.py), ставит атрибут
 * {@link #ATTRIBUTE}: аккаунт проекта, не привязанный к провайдеру {@link #STAFF_ALIAS}, получает токен без прав управления
 * ({@link AdminSecondFactorRules#PRIVILEGED_PERMISSIONS}: роли и их выдача, учётные данные людей, способы входа, сервисы проекта) — как бы ни была выдана роль.
 * Публичная страница входа проекта (подбор паролей, регистрация) до таких прав не достаёт.
 */
final class StaffOnlyRules {

    /** Атрибут realm: «true» — права управления получают только рабочие аккаунты. Ставит link-staff.py. */
    static final String ATTRIBUTE = "platform.staff-only-admin";

    /** Алиас провайдера входа сотрудников в realm проекта. */
    static final String STAFF_ALIAS = "staff";

    private StaffOnlyRules() {
    }

    static boolean enabled(Function<String, String> realmAttribute) {
        return "true".equals(realmAttribute.apply(ATTRIBUTE));
    }

    /** Права без прав управления; порядок остальных сохраняется. */
    static List<String> withoutManagement(List<String> permissions) {
        return permissions.stream().filter(permission -> !AdminSecondFactorRules.PRIVILEGED_PERMISSIONS.contains(permission)).toList();
    }
}
