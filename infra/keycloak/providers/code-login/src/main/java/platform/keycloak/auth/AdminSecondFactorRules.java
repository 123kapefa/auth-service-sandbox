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
 * фактором не считается. Главное правило: если у человека УЖЕ есть фактор, а в этом входе он не предъявлен, завести
 * новый фактор нельзя — иначе тот, кто знает пароль, подключил бы своё приложение-аутентификатор. Регистрация нового
 * фактора ({@link Requirement#SETUP}) разрешена только тому, у кого фактора нет вообще (первичная настройка).
 * Как это работает на входе ({@link #evaluate}):
 * <ul>
 *   <li>Фактора нет — вход не завершается, пока человек не настроит TOTP или ключ (действие
 *       platform-admin-second-factor, пропустить нельзя).</li>
 *   <li>Есть TOTP — код из приложения спрашивает штатный условный шаг потока «platform conditional 2FA»: он включается
 *       самим наличием приложения у человека и от общего переключателя 2FA проекта не зависит. Вход ключом доступа
 *       этот шаг пропускает: ключ — тоже второй фактор.</li>
 *   <li>Есть только ключ, а вошли паролем, кодом или внешним входом — ключ в этом входе не предъявлен: показывается
 *       экран «войдите ключом» без настройки чего-либо нового, вход не завершается.</li>
 *   <li>Ключи доступа выключены в проекте — ключ войти не поможет, он не считается (тогда у человека без приложения
 *       «фактора нет» и ему предлагается настроить приложение).</li>
 *   <li>Внешний вход (Яндекс ID, Госуслуги): фактор у провайдера мы не проверяем и не считаем — требование то же, что
 *       везде; приложение-аутентификатор после внешнего входа спрашивается штатным шагом.</li>
 *   <li>Вход по уже открытой SSO-сессии (канал session): способ входа неизвестен. Консервативно: сессия считается
 *       выполнившей требование, только если в ней стоит заметка пользовательской сессии
 *       ({@link #SESSION_NOTE}), которую ставит успешное прохождение фактора (вход ключом, код из приложения, настройка
 *       фактора). Заметки нет (сессия открыта до включения требования, вошли без фактора) — требование не выполнено:
 *       у человека без фактора — первичная настройка, у остальных — экран «войдите заново» и закрытие этой SSO-сессии,
 *       чтобы повторный вход прошёл с фактором.</li>
 * </ul>
 * <p>
 * Известные ограничения (не исправляются этим требованием): уже выданные токены, refresh-токены и открытые сессии
 * приложений остаются в силе до своего срока — включение настройки их не завершает; клиенты с прямой выдачей по
 * паролю (direct grant: dev-cli, manager-1c-cli) вне требования — второй фактор спрашивается только в браузерном входе.
 */
final class AdminSecondFactorRules {

    /** Атрибут realm: true — требовать второй фактор у ролей с правами управления. */
    static final String ENABLED = "platform.mfa.admin-required";

    /** Заметка пользовательской (SSO) сессии: в ней при входе предъявлен второй фактор. */
    static final String SESSION_NOTE = "platform.admin-second-factor.passed";
    static final String SESSION_NOTE_VALUE = "true";

    /**
     * Права, дающие роли «управление»: роли и их выдача, учётные данные людей, способы входа проекта, сервисы проекта.
     * Это не список «свежего входа при выдаче ролей» в сервисе (UserRolesHandler.PrivilegedPermissions) — другая модель.
     * Такой же список — в сервисе (AdminSecondFactorRequirement.PrivilegedPermissions), совпадение проверяет тест
     * сервиса (AdminSecondFactorPermissionsTests).
     */
    static final List<String> PRIVILEGED_PERMISSIONS = List.of(
        "users.roles.manage", "roles.manage", "users.credentials.manage", "sign-in.manage", "services.manage");

    /** Что делать с входом сейчас. */
    enum Requirement {
        /** Ничего: требование выключено, не касается человека или фактор предъявлен. */
        NONE,
        /** Фактора у человека нет вообще: первичная настройка (TOTP или ключ), пропустить нельзя. */
        SETUP,
        /** Есть только ключ доступа, а вошли без него: войти ключом; регистрировать ничего нельзя. */
        SIGN_IN_WITH_KEY,
        /** Открытая сессия без отметки фактора, а фактор есть: войти заново, с фактором. */
        SIGN_IN_AGAIN
    }

    private AdminSecondFactorRules() {
    }

    static boolean enabled(Function<String, String> attribute) {
        return Boolean.parseBoolean(attribute.apply(ENABLED));
    }

    /**
     * Что требуется от этого входа.
     *
     * @param enabled        требование включено в проекте
     * @param serviceAccount служебная учётка (ключ сервиса): не затронута
     * @param privileged     у человека есть роль с привилегированным правом
     * @param hasTotp        есть приложение-аутентификатор
     * @param hasPasskey     есть ключ доступа
     * @param passkeysUsable ключами доступа можно войти (включены в проекте): иначе ключ человека не считается
     * @param channel        способ этого входа (ConsentChannel): password, passkey, phone-code, email-code, external:*, session
     * @param sessionPassed  в открытой SSO-сессии стоит заметка {@link #SESSION_NOTE}; имеет смысл только для канала session
     */
    static Requirement evaluate(boolean enabled, boolean serviceAccount, boolean privileged, boolean hasTotp, boolean hasPasskey,
                                boolean passkeysUsable, String channel, boolean sessionPassed) {
        if (!enabled || serviceAccount || !privileged || ConsentChannel.PASSKEY.equals(channel)) {
            return Requirement.NONE; // вошли ключом — это и есть второй фактор
        }
        boolean key = hasPasskey && passkeysUsable;
        if (ConsentChannel.SESSION.equals(channel)) {
            if (sessionPassed) {
                return Requirement.NONE;
            }
            if (!hasTotp && !key) {
                return Requirement.SETUP;
            }
            return hasTotp ? Requirement.SIGN_IN_AGAIN : Requirement.SIGN_IN_WITH_KEY;
        }
        if (hasTotp) {
            return Requirement.NONE; // код из приложения спросил штатный шаг потока
        }
        return key ? Requirement.SIGN_IN_WITH_KEY : Requirement.SETUP;
    }

    /**
     * Предъявлен ли в этом входе второй фактор (тогда сессии ставится {@link #SESSION_NOTE}): вошли ключом, либо у
     * человека есть приложение и вход не по открытой сессии (код из приложения спросил штатный шаг).
     */
    static boolean factorPresented(boolean hasTotp, String channel) {
        return ConsentChannel.PASSKEY.equals(channel) || (hasTotp && !ConsentChannel.SESSION.equals(channel));
    }
}
