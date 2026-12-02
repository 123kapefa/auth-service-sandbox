package platform.keycloak.auth;

import java.io.IOException;
import java.util.Optional;
import java.util.regex.Pattern;

import com.fasterxml.jackson.databind.JsonNode;

import org.jboss.logging.Logger;
import org.keycloak.http.simple.SimpleHttp;
import org.keycloak.http.simple.SimpleHttpRequest;
import org.keycloak.http.simple.SimpleHttpResponse;
import org.keycloak.models.KeycloakSession;

/**
 * Телефония по простому HTTP-протоколу (его понимает заглушка стенда, infra/idp-stub):
 * <ul>
 *   <li>POST {url}/call, phone=79990000001 → 200 {"code":"1234"} — звонок-сброс, code — последние 4 цифры номера,
 *       с которого звонят;</li>
 *   <li>POST {url}/sms, phone, code, text → 200 — SMS (у уведомления code нет).</li>
 * </ul>
 * Любой другой ответ или ошибка сети — «не удалось» (у звонка тогда — запасная SMS).
 */
final class HttpPhoneProvider implements PhoneProvider {

    private static final Logger LOG = Logger.getLogger(HttpPhoneProvider.class);
    private static final Pattern CALL_CODE = Pattern.compile("^\\d{4}$");

    private final String url;

    HttpPhoneProvider(String url) {
        this.url = url.replaceAll("/+$", "");
    }

    @Override
    public Optional<String> call(KeycloakSession session, String phone) {
        try (SimpleHttpResponse response = SimpleHttp.create(session).doPost(url + "/call").param("phone", phone).asResponse()) {
            if (response.getStatus() != 200) {
                LOG.warnf("Звонок на %s не удался: провайдер ответил %d", PersonalData.maskPhone(phone), response.getStatus());
                return Optional.empty();
            }
            JsonNode json = response.asJson();
            String code = json == null ? "" : json.path("code").asText();
            return CALL_CODE.matcher(code).matches() ? Optional.of(code) : Optional.empty();
        } catch (IOException e) {
            LOG.warnf("Звонок на %s не удался: %s", PersonalData.maskPhone(phone), PersonalData.errorType(e));
            return Optional.empty();
        }
    }

    @Override
    public boolean sms(KeycloakSession session, String phone, String code) {
        return send(session, phone, code, PhoneProvider.smsText(code));
    }

    @Override
    public boolean message(KeycloakSession session, String phone, String text) {
        return send(session, phone, null, text);
    }

    private boolean send(KeycloakSession session, String phone, String code, String text) {
        SimpleHttpRequest request = SimpleHttp.create(session).doPost(url + "/sms").param("phone", phone).param("text", text);
        if (code != null) {
            request.param("code", code);
        }
        try (SimpleHttpResponse response = request.asResponse()) {
            if (response.getStatus() != 200) {
                LOG.warnf("SMS на %s не ушла: провайдер ответил %d", PersonalData.maskPhone(phone), response.getStatus());
                return false;
            }
            return true;
        } catch (IOException e) {
            LOG.warnf("SMS на %s не ушла: %s", PersonalData.maskPhone(phone), PersonalData.errorType(e));
            return false;
        }
    }
}
