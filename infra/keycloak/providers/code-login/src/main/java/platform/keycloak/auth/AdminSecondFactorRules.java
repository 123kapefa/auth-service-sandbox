package platform.keycloak.auth;

import java.util.List;
import java.util.function.Function;

/**
 * Второй фактор для ролей с правами управления (17.1), без Keycloak. Настройка проекта — атрибут realm
 * platform.mfa.admin-required (true/false; по умолчанию выключено — вход существующих проектов не меняется).
 * <p>
 * Кому нужен: человеку, у которого в любом приложении проекта есть роль (выданная прямо, через составную роль,
 * группу или роль по умолчанию), дающая хотя бы одно право из {@link #PRIVILEGED_PERMISSIONS}. Покупатели и служебные
 * учётки (ключи сервисов) не затронуты.
 * <p>
 * Что считается вторым фактором: приложение-аутентификатор (TOTP) или ключ доступа. Вход по коду на телефон или почту
 * фактором не считается. Как требование работает на входе:
 * <ul>
 *   <li>Фактора нет — вход не завершается, пока человек не настроит TOTP или ключ (действие
 *       platform-admin-second-factor, пропустить нельзя).</li>
 *   <li>Есть TOTP — код из приложения спрашивает штатный условный шаг потока «platform conditional 2FA»: он включается
 *       самим наличием приложения у человека и от общего переключателя 2FA проекта не зависит. Вход ключом доступа
 *       этот шаг пропускает: ключ — тоже второй фактор.</li>
 *   <li>Есть только ключ, а вошли паролем, кодом или внешним входом — ключ в этом входе не предъявлен, второго
 *       фактора нет: человеку предлагается настроить приложение-аутентификатор (или войти ключом в следующий раз).</li>
 *   <li>Внешний вход (Яндекс ID, Госуслуги): фактор у провайдера мы не проверяем и не считаем — требование то же, что
 *       везде (по умолчанию «требовать»); приложение-аутентификатор после внешнего входа спрашивается штатным шагом.</li>
 *   <li>Вход по уже открытой SSO-сессии: способ входа неизвестен — проверяем только, что фактор вообще есть. Человеку,
 *       которому только что выдали роль администратора, требование применится при следующем входе.</li>
 * </ul>
 */
final class AdminSecondFactorRules {

    /** Атрибут realm: true — требовать второй фактор у ролей с правами управления. */
    static final String ENABLED = "platform.mfa.admin-required";

    /**
     * Права, дающие роли «управление»: те же, на которые сервис требует недавний вход при выдаче ролей
     * (UserRolesHandler.PrivilegedPermissions). Список — в одном месте плагина; такой же список — в сервисе, совпадение
     * проверяет тест сервиса (AdminSecondFactorPermissionsTests).
     */
    static final List<String> PRIVILEGED_PERMISSIONS = List.of("users.roles.manage", "roles.manage");

    private AdminSecondFactorRules() {
    }

    static boolean enabled(Function<String, String> attribute) {
        return Boolean.parseBoolean(attribute.apply(ENABLED));
    }

    /**
     * Нужно ли сейчас настроить второй фактор.
     *
     * @param enabled    требование включено в проекте
     * @param privileged у человека есть роль с привилегированным правом
     * @param hasTotp    есть приложение-аутентификатор
     * @param hasPasskey есть ключ доступа
     * @param channel    способ этого входа (ConsentChannel): password, passkey, phone-code, email-code, external:*, session
     */
    static boolean needsSetup(boolean enabled, boolean privileged, boolean hasTotp, boolean hasPasskey, String channel) {
        if (!enabled || !privileged || hasTotp) {
            return false; // TOTP есть: код спросит штатный шаг потока (или вошли ключом)
        }
        if (!hasPasskey) {
            return true;
        }
        // Ключ есть: он считается, если им вошли; по открытой сессии способ неизвестен — фактор есть, достаточно.
        return !ConsentChannel.PASSKEY.equals(channel) && !ConsentChannel.SESSION.equals(channel);
    }
}
