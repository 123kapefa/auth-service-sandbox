package platform.keycloak.auth;

import org.keycloak.events.Details;
import org.keycloak.sessions.AuthenticationSessionModel;

/**
 * Каким способом человек вошёл — для записи согласия (15.1): phone-code, email-code, password, passkey,
 * external:{провайдер}. Код и форма входа оставляют заметку в сессии входа; внешний вход Keycloak записывает сам
 * (заметка сессии пользователя identity_provider). Нет ни того ни другого — вход по уже открытой сессии: «session».
 */
final class ConsentChannel {

    /** Заметка входа: способ входа (ставят CodeLoginAuthenticator и PasswordLoginForm). */
    static final String NOTE = "platform.consent.channel";

    static final String PHONE_CODE = "phone-code";
    static final String EMAIL_CODE = "email-code";
    static final String PASSWORD = "password";
    static final String PASSKEY = "passkey";
    static final String SESSION = "session";

    private ConsentChannel() {
    }

    static String external(String provider) {
        return "external:" + provider;
    }

    static String of(AuthenticationSessionModel auth) {
        String provider = auth.getUserSessionNotes().get(Details.IDENTITY_PROVIDER);
        if (provider != null && !provider.isBlank()) {
            return external(provider);
        }
        String note = auth.getAuthNote(NOTE);
        return note == null || note.isBlank() ? SESSION : note;
    }
}
