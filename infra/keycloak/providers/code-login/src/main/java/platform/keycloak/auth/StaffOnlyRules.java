package platform.keycloak.auth;

import java.util.List;
import java.util.function.Function;

/**
 * «Права управления — только у рабочих аккаунтов» (19.5, ADR 0039). Realm проекта, связанный со входом сотрудников (scripts/project/link-staff.py), ставит атрибут
 * {@link #ATTRIBUTE}: сессия, начатая не через провайдер {@link #STAFF_ALIAS} (вход паролем или кодом на публичной странице проекта), получает токен без прав управления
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

    /**
     * Права области админки сервиса входа (ревью 19.9): всё, чем админ управляет людьми и проектом. Вне сессии через staff их нет вообще, а не только «прав управления»:
     * иначе пароль админа на публичной странице проекта давал бы смену номера покупателя, блокировки, просмотр людей и журнала. profile.view и права приложений не режутся.
     */
    static final java.util.List<String> ADMIN_AREA_PERMISSIONS = java.util.List.of(
        "users.view", "users.block", "users.roles.manage", "users.sessions.manage", "users.credentials.manage", "users.phone.change", "audit.view",
        "services.manage", "branding.manage", "apps.manage", "external-login.manage", "invitations.manage", "sign-in.manage", "roles.manage");

    /**
     * Сессия начата через вход сотрудников: у сессии есть пользователь на стороне провайдера (его Keycloak записывает при создании сессии, позже он не меняется), и это
     * тот самый, с кем аккаунт привязан к провайдеру staff. Заметка identity_provider для этого не годится: привязка провайдера к уже открытой сессии паролем
     * (kc_action=idp_link) ставит её задним числом.
     */
    static boolean viaStaff(String sessionBrokerUserId, String staffLinkUserId) {
        // Keycloak пишет «алиас провайдера.пользователь у провайдера» (OIDCIdentityProvider: getAlias() + "." + id).
        return sessionBrokerUserId != null && staffLinkUserId != null && sessionBrokerUserId.equals(STAFF_ALIAS + "." + staffLinkUserId);
    }

    static boolean enabled(Function<String, String> realmAttribute) {
        return "true".equals(realmAttribute.apply(ATTRIBUTE));
    }

    /** Права без прав области админки; порядок остальных сохраняется. */
    static List<String> withoutAdminArea(List<String> permissions) {
        return permissions.stream().filter(permission -> !ADMIN_AREA_PERMISSIONS.contains(permission)).toList();
    }
}
