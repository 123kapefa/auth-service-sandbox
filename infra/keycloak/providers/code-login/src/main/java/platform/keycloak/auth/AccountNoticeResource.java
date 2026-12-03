package platform.keycloak.auth;

import java.io.IOException;
import java.text.MessageFormat;
import java.time.Clock;
import java.time.Instant;
import java.time.LocalDate;
import java.time.ZoneId;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Properties;

import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.NotAuthorizedException;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.Response;

import org.jboss.logging.Logger;
import org.keycloak.common.enums.SslRequired;
import org.keycloak.email.EmailException;
import org.keycloak.models.AdminRoles;
import org.keycloak.models.ClientModel;
import org.keycloak.models.Constants;
import org.keycloak.models.KeycloakSession;
import org.keycloak.models.RealmModel;
import org.keycloak.models.RoleModel;
import org.keycloak.models.UserModel;
import org.keycloak.services.managers.AppAuthManager;
import org.keycloak.services.managers.AuthenticationManager.AuthResult;
import org.keycloak.services.resource.RealmResourceProvider;

/**
 * /realms/{realm}/platform-account-notice/users/{userId} — уведомить человека об изменении в его аккаунте (10.3:
 * способ входа выключен, включён, внешний вход отвязан, админ вернул способы по умолчанию; 16.2 — поддержка сменила номер). Письмо в оформлении проекта, если есть почта;
 * иначе SMS (она платная — только когда письмо послать некуда). О смене номера поддержкой — только письмо: SMS ушла бы на новый номер, а прежний уже не тот. Вызывает сервис входа токеном служебной учётки —
 * нужна роль manage-users (realm-management), которая у неё и так есть, чтобы менять пользователей.
 * Тело: {"event": "disabled" | "enabled" | "reset", "method": "password" | "phone-code" | "email-code"} или
 * {"event": "unlinked", "method": "yandex" | "esia"} или {"event": "phone-changed", "method": "<новый номер, уже со скрытыми цифрами>"}.
 * Вход с нового устройства (17.2): {"event": "new-device", "device": "Chrome · macOS", "at": "2026-12-03T11:05:00Z", "place": "203.0.*.*", "link": "https://…/account/devices"} —
 * письмо на подтверждённую почту; SMS — только если подтверждённой почты нет совсем, есть номер и дневной бюджет SMS проекта (настройки кодов) не исчерпан (расход
 * учитывается вместе с кодами). Решение «новое ли устройство», выключение человеком и ограничение частоты — в сервисе входа.
 * Ссылка link необязательна (нет надёжного публичного адреса — письмо без неё); присланная проверяется: https (http — только если realm не требует SSL), без логина и пробелов.
 * Выключение уведомлений человеком (17.2): {"event": "new-device-notices-off"} — письмо «уведомления выключены; если это не вы — смените пароль и включите обратно», каналы те же.
 * Привязка внешнего входа (17.4): {"event": "linked", "method": "yandex" | "esia"} — «к вашему аккаунту привязан вход через …»: письмо на подтверждённую почту, иначе SMS в рамках
 * дневного бюджета (как у new-device). Сам плагин шлёт его, когда человек подтвердил привязку (LinkNotice).
 * Ответ: {"sent": "email" | "sms" | "none" | "budget"} (budget — только у new-device, new-device-notices-off и linked: почты нет, а бюджет SMS исчерпан).
 */
public final class AccountNoticeResource implements RealmResourceProvider {

    static final String TEMPLATE = "platform-sign-in-methods.ftl";
    static final String PHONE_CHANGED = "phone-changed";
    static final String PHONE_TEMPLATE = "platform-phone-changed.ftl";
    static final String LINKED = "linked";
    static final String LINKED_TEMPLATE = "platform-external-linked.ftl";
    static final List<String> EVENTS = List.of("disabled", "enabled", "unlinked", "reset", PHONE_CHANGED, NewDeviceNoticeRules.EVENT,
        NewDeviceNoticeRules.EVENT_OFF, LINKED);

    private static final Logger LOG = Logger.getLogger(AccountNoticeResource.class);

    private final KeycloakSession session;

    public AccountNoticeResource(KeycloakSession session) {
        this.session = session;
    }

    /** Тело запроса. */
    public static final class Notice {
        public String event;
        public String method;
        /** new-device: браузер и система. */
        public String device;
        /** new-device: когда вошли, ISO-8601 UTC. */
        public String at;
        /** new-device: подсеть IP со скрытыми частями. */
        public String place;
        /** new-device: ссылка на «Устройства» кабинета. */
        public String link;
    }

    @Override
    public Object getResource() {
        return this;
    }

    @Override
    public void close() {
    }

    @POST
    @Path("users/{userId}")
    @Consumes(MediaType.APPLICATION_JSON)
    @Produces(MediaType.APPLICATION_JSON)
    public Response notify(@PathParam("userId") String userId, Notice notice) {
        RealmModel realm = session.getContext().getRealm();
        Response denied = checkCaller(realm);
        if (denied != null) {
            return denied;
        }
        if (notice == null || !EVENTS.contains(notice.event) || !validMethod(notice, allowHttp(realm))) {
            return Response.status(Response.Status.BAD_REQUEST).entity(Map.of("error", "invalid_notice"))
                .type(MediaType.APPLICATION_JSON).build();
        }
        UserModel user = session.users().getUserById(realm, userId);
        if (user == null) {
            return Response.status(Response.Status.NOT_FOUND).entity(Map.of("error", "user_not_found"))
                .type(MediaType.APPLICATION_JSON).build();
        }

        String sent = switch (notice.event) {
            case NewDeviceNoticeRules.EVENT -> sendNewDevice(realm, user, notice);
            case NewDeviceNoticeRules.EVENT_OFF -> sendNoticesOff(realm, user);
            case LINKED -> sendLinked(realm, user, notice.method);
            default -> send(realm, user, notice);
        };
        return Response.ok(Map.of("sent", sent)).build();
    }

    private String send(RealmModel realm, UserModel user, Notice notice) {
        try {
            Properties messages = AccountNotices.messages(session, realm, user);
            Locale locale = session.getContext().resolveLocale(user);
            String text = text(messages, locale, notice, AccountNotices.realmName(realm));
            String notYou = messages.getProperty("platformSignInMethodsNotYou", "");
            if (PHONE_CHANGED.equals(notice.event)) {
                // Смена номера поддержкой: только письмо (шаблон и тема — как у смены номера самим человеком).
                return AccountNotices.email(session, realm, user, "platformPhoneChangedEmailSubject", PHONE_TEMPLATE, text, notYou)
                    ? "email" : "none";
            }
            if (AccountNotices.email(session, realm, user, "platformSignInMethodsEmailSubject", TEMPLATE, text, notYou)) {
                return "email";
            }
            String phone = AccountNotices.phone(user);
            if (phone != null) {
                return AccountNotices.phoneProvider(session).message(session, phone, (text + " " + notYou).trim()) ? "sms" : "none";
            }
            return "none";
        } catch (EmailException | IOException e) {
            LOG.warnf("Уведомление о способах входа для %s не отправлено: %s", user.getId(), PersonalData.errorType(e));
            return "none";
        }
    }

    private String sendNewDevice(RealmModel realm, UserModel user, Notice notice) {
        try {
            Properties messages = AccountNotices.messages(session, realm, user);
            Locale locale = session.getContext().resolveLocale(user);
            CodeLoginAuthenticatorFactory codeLogin = AccountNotices.codeLogin(session);
            ZoneId zone = codeLogin == null ? ZoneId.of("UTC") : codeLogin.policy(realm).zone();
            String project = AccountNotices.realmName(realm);
            return switch (NewDeviceNoticeRules.channel(user.getEmail(), user.isEmailVerified(), AccountNotices.phone(user))) {
                case EMAIL -> {
                    Map<String, Object> extra = new HashMap<>();
                    extra.put("noticeDetails", NewDeviceNoticeRules.details(messages, locale, notice, zone));
                    if (NewDeviceNoticeRules.hasLink(notice.link)) {
                        extra.put("noticeLink", notice.link);
                        extra.put("noticeLinkLabel", messages.getProperty("platformNewDeviceButton", "Devices"));
                    } else {
                        // Надёжного адреса кабинета нет: вместо кнопки — подсказка, где искать раздел.
                        extra.put("noticeLinkHint", messages.getProperty("platformNewDeviceNoLink", ""));
                    }
                    yield AccountNotices.email(session, realm, user, "platformNewDeviceEmailSubject", NewDeviceNoticeRules.TEMPLATE,
                        NewDeviceNoticeRules.format(messages, locale, "platformNewDeviceText", project),
                        messages.getProperty("platformNewDeviceNotYou", ""), extra)
                        ? "email" : "none";
                }
                case SMS -> sendSms(realm, user, NewDeviceNoticeRules.sms(messages, locale, project, notice, zone), codeLogin);
                case NONE -> "none";
            };
        } catch (EmailException | IOException | RuntimeException e) {
            LOG.warnf("Уведомление о новом устройстве для %s не отправлено: %s", user.getId(), PersonalData.errorType(e));
            return "none";
        }
    }

    // Человек выключил уведомления о новых устройствах (17.2): те же каналы и бюджет SMS, что у уведомления о новом устройстве.
    private String sendNoticesOff(RealmModel realm, UserModel user) {
        try {
            Properties messages = AccountNotices.messages(session, realm, user);
            Locale locale = session.getContext().resolveLocale(user);
            String project = AccountNotices.realmName(realm);
            return switch (NewDeviceNoticeRules.channel(user.getEmail(), user.isEmailVerified(), AccountNotices.phone(user))) {
                case EMAIL -> AccountNotices.email(session, realm, user, "platformNewDeviceNoticesOffEmailSubject", NewDeviceNoticeRules.TEMPLATE_OFF,
                    NewDeviceNoticeRules.format(messages, locale, "platformNewDeviceNoticesOffText", project),
                    messages.getProperty("platformNewDeviceNoticesOffNotYou", "")) ? "email" : "none";
                case SMS -> sendSms(realm, user, NewDeviceNoticeRules.smsOff(messages, locale, project), AccountNotices.codeLogin(session));
                case NONE -> "none";
            };
        } catch (EmailException | IOException | RuntimeException e) {
            LOG.warnf("Уведомление о выключении уведомлений для %s не отправлено: %s", user.getId(), PersonalData.errorType(e));
            return "none";
        }
    }

    // Привязан внешний вход (17.4): те же каналы и бюджет SMS, что у уведомления о новом устройстве.
    String sendLinked(RealmModel realm, UserModel user, String provider) {
        try {
            Properties messages = AccountNotices.messages(session, realm, user);
            Locale locale = session.getContext().resolveLocale(user);
            String project = AccountNotices.realmName(realm);
            String method = messages.getProperty(methodKey(provider), provider);
            return switch (NewDeviceNoticeRules.channel(user.getEmail(), user.isEmailVerified(), AccountNotices.phone(user))) {
                case EMAIL -> AccountNotices.email(session, realm, user, "platformExternalLinkedEmailSubject", LINKED_TEMPLATE,
                    NewDeviceNoticeRules.format(messages, locale, "platformExternalLinkedText", project, method),
                    messages.getProperty("platformExternalLinkedNotYou", "")) ? "email" : "none";
                case SMS -> sendSms(realm, user, NewDeviceNoticeRules.format(messages, locale, "platformExternalLinkedSms", project, method),
                    AccountNotices.codeLogin(session));
                case NONE -> "none";
            };
        } catch (EmailException | IOException | RuntimeException e) {
            LOG.warnf("Уведомление о привязке внешнего входа для %s не отправлено: %s", user.getId(), PersonalData.errorType(e));
            return "none";
        }
    }

    // Письма с такой ссылкой http допустимы, только когда realm не требует SSL (стенд, разработка).
    private static boolean allowHttp(RealmModel realm) {
        return realm.getSslRequired() == SslRequired.NONE;
    }

    // SMS — самый крайний случай: платная. Нужны телефония, разрешённый SMS-канал и страна номера; расход занимает слот в дневном бюджете кодов (атомарно), исчерпан — «budget».
    private String sendSms(RealmModel realm, UserModel user, String text, CodeLoginAuthenticatorFactory codeLogin) {
        PhoneProvider phone = AccountNotices.phoneProvider(session);
        String number = AccountNotices.phone(user);
        if (codeLogin == null || !phone.available() || number == null) {
            return "none";
        }
        CodeLimitPolicy policy = codeLogin.policy(realm);
        CodeTarget target = new CodeTarget(CodeTarget.Channel.SMS, number);
        if (!policy.allows(CodeDelivery.SMS) || !new CodeLimits(policy).countryAllowed(target)) {
            return "none";
        }
        Instant now = Clock.systemUTC().instant();
        LocalDate today = LocalDate.ofInstant(now, policy.zone());
        List<Map.Entry<String, Integer>> spend = new ArrayList<>();
        if (!new CodeLimitStore(session, realm).reserveSpend(CodeDelivery.SMS, policy, today, spend)) {
            LOG.infof("[NEW DEVICE] %s: SMS не отправлена — дневной бюджет исчерпан", realm.getName());
            return "budget";
        }
        // Расход уже занят и не возвращается, даже если провайдер не ответил (как у кодов: SMS могла уйти).
        boolean sent = phone.message(session, number, text);
        if (sent) {
            CodeMetrics.global().sent(realm.getName(), CodeDelivery.SMS, policy.smsCost());
        }
        return sent ? "sms" : "none";
    }

    // У reset способа нет, у unlinked — провайдер (незнакомый — алиасом), у остальных — способ из SignInMethods.ALL.
    static boolean validMethod(Notice notice, boolean allowHttp) {
        return switch (notice.event) {
            case NewDeviceNoticeRules.EVENT -> NewDeviceNoticeRules.valid(notice, allowHttp);
            case "reset", NewDeviceNoticeRules.EVENT_OFF -> true;
            case "unlinked", PHONE_CHANGED, LINKED -> notice.method != null && !notice.method.isBlank();
            default -> SignInMethods.ALL.contains(notice.method);
        };
    }

    // «В Магазин выключен вход по паролю.» — тексты из темы писем (их же видит письмо и SMS).
    static String text(Properties messages, Locale locale, Notice notice, String realmName) {
        String key = switch (notice.event) {
            case "disabled" -> "platformSignInMethodsDisabledText";
            case "enabled" -> "platformSignInMethodsEnabledText";
            case "unlinked" -> "platformSignInMethodsUnlinkedText";
            case PHONE_CHANGED -> "platformPhoneChangedBySupportText";
            default -> "platformSignInMethodsResetText";
        };
        String method = notice.method == null ? "" : messages.getProperty(methodKey(notice.method), notice.method);
        return new MessageFormat(messages.getProperty(key, key), locale).format(new Object[] {realmName, method});
    }

    private static String methodKey(String method) {
        return switch (method) {
            case SignInMethods.PASSWORD -> "platformSignInMethodPassword";
            case SignInMethods.PHONE_CODE -> "platformSignInMethodPhoneCode";
            case SignInMethods.EMAIL_CODE -> "platformSignInMethodEmailCode";
            default -> {
                String provider = ExternalProviders.messageKey(method);
                yield provider == null ? method : provider;
            }
        };
    }

    private Response checkCaller(RealmModel realm) {
        AuthResult auth;
        try {
            auth = new AppAuthManager.BearerTokenAuthenticator(session).authenticate();
        } catch (NotAuthorizedException e) {
            auth = null;
        }
        if (auth == null || auth.getUser() == null) {
            return Response.status(Response.Status.UNAUTHORIZED).build();
        }
        ClientModel management = realm.getClientByClientId(Constants.REALM_MANAGEMENT_CLIENT_ID);
        RoleModel role = management == null ? null : management.getRole(AdminRoles.MANAGE_USERS);
        if (role == null || !auth.getUser().hasRole(role)) {
            return Response.status(Response.Status.FORBIDDEN).build();
        }
        return null;
    }
}
