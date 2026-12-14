package platform.keycloak.auth;

import java.util.Map;
import java.util.Set;
import java.util.function.Function;

import org.keycloak.authentication.authenticators.util.AuthenticatorUtils;
import org.keycloak.common.util.Time;
import org.keycloak.models.Constants;
import org.keycloak.models.RealmModel;
import org.keycloak.models.UserSessionModel;
import org.keycloak.sessions.AuthenticationSessionModel;

/**
 * Когда человек в последний раз подтвердил себя вторым фактором (17.5) — claim mfa_at в токене (секунды Unix).
 * <p>
 * Стандартного признака в токене Keycloak 26.4.7 нет: acr — это уровень LoA потока (в потоках проекта условий LoA нет,
 * поэтому «1» при любом входе), а amr требует отдельный маппер и настройку «ссылки на метод» у каждого шага каждого
 * потока, и ключ доступа в него не попадает (он проверяется внутри формы входа, а не отдельным шагом). Поэтому признак
 * собираем из двух источников:
 * <ul>
 *   <li>штатный шаг «код из приложения» (auth-otp-form), «код восстановления» (auth-recovery-authn-code-form) и
 *       шаги ключей WebAuthn — Keycloak сам хранит время выполнения каждого шага в заметке пользовательской сессии
 *       authenticators-completed (ей же пользуется amr); от прошлых входов сессии она наследуется, поэтому смотрим
 *       только на шаги из {@link #FACTORS};</li>
 *   <li>вход ключом доступа (проверяется формой входа) и предъявление уже настроенного фактора в обязательном действии 17.1
 *       (но НЕ его первичная настройка: иначе украденная сессия заводила бы свой фактор и получала подтверждение) — заметка
 *       {@link #NOTE} с временем; вход паролем или кодом на телефон/почту записывает в неё 0, чтобы время прошлого
 *       входа ключом не засчиталось новому входу.</li>
 * </ul>
 * Сервис, проверяющий токен, сверяет mfa_at с auth_time (второй фактор был в этом входе) — см. Platform.Authentication.
 */
final class SecondFactorAt {

    /** Заметка пользовательской сессии: время (секунды Unix) последнего подтверждения ключом доступа или предъявления фактора; 0 — вход без фактора. */
    static final String NOTE = "platform.second-factor.at";

    /**
     * Заметка сессии проекта со временем второго фактора, предъявленного во входе сотрудников (19.1, ADR 0039): её при каждом входе через
     * провайдера staff ставит штатный маппер провайдера «User Session Note Mapper» (claim mfa_at → заметка mfa_at). Сессия проекта шагов
     * потока с фактором не проходит, поэтому без этой заметки mfa_at в проекте был бы пуст. Заметка серверная: клиент подделать её не может.
     */
    static final String STAFF_NOTE = "mfa_at";

    /** Шаги потока, успешное прохождение которых — второй фактор. */
    static final Set<String> FACTORS = Set.of(
        "auth-otp-form", "auth-recovery-authn-code-form", "webauthn-authenticator", "webauthn-authenticator-passwordless");

    private SecondFactorAt() {
    }

    /** Вход состоялся: фактор предъявлен (ключ доступа) — время сейчас, иначе 0 (стирает отметку прошлого входа). */
    static void signedIn(AuthenticationSessionModel auth, boolean secondFactor) {
        auth.setUserSessionNote(NOTE, Long.toString(secondFactor ? Time.currentTime() : 0));
    }

    /** Фактор предъявлен в этом входе (действие 17.1; при первичной настройке не вызывается). */
    static void mark(AuthenticationSessionModel auth) {
        signedIn(auth, true);
    }

    /** В открытой сессии: то же, что {@link #mark(AuthenticationSessionModel)}. */
    static void mark(UserSessionModel session) {
        session.setNote(NOTE, Long.toString(Time.currentTime()));
    }

    /** Время последнего подтверждения вторым фактором в сессии; 0 — не было. */
    static long lastAt(RealmModel realm, UserSessionModel session) {
        Function<String, String> authenticatorOf = executionId -> {
            var execution = realm.getAuthenticationExecutionById(executionId);
            return execution == null ? null : execution.getAuthenticator();
        };
        return lastAt(session.getNote(NOTE), session.getNote(STAFF_NOTE), completed(session.getNote(Constants.AUTHENTICATORS_COMPLETED)), authenticatorOf);
    }

    /** Без заметки входа сотрудников (проект без провайдера staff). */
    static long lastAt(String note, Map<String, Integer> completed, Function<String, String> authenticatorOf) {
        return lastAt(note, null, completed, authenticatorOf);
    }

    /**
     * @param note            значение заметки {@link #NOTE} (null, пусто или не число — 0)
     * @param staffNote       значение заметки {@link #STAFF_NOTE} (время фактора во входе сотрудников; null — входа через staff не было)
     * @param completed       шаг потока (id) → время прохождения, из заметки authenticators-completed
     * @param authenticatorOf id шага → идентификатор аутентификатора (auth-otp-form…); неизвестный шаг — null
     */
    static long lastAt(String note, String staffNote, Map<String, Integer> completed, Function<String, String> authenticatorOf) {
        long latest = Math.max(parse(note), parse(staffNote));
        for (Map.Entry<String, Integer> step : completed.entrySet()) {
            String authenticator = authenticatorOf.apply(step.getKey());
            if (authenticator != null && FACTORS.contains(authenticator) && step.getValue() != null) {
                latest = Math.max(latest, step.getValue());
            }
        }
        return Math.max(latest, 0);
    }

    private static Map<String, Integer> completed(String note) {
        try {
            return AuthenticatorUtils.parseCompletedExecutions(note);
        } catch (RuntimeException e) {
            return Map.of(); // чужой формат заметки — как будто шагов нет
        }
    }

    private static long parse(String note) {
        if (note == null || note.isBlank()) {
            return 0;
        }
        try {
            return Long.parseLong(note.trim());
        } catch (NumberFormatException e) {
            return 0;
        }
    }
}
