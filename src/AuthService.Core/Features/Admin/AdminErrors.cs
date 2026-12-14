using SharedKernel;

namespace AuthService.Core.Features.Admin;

public static class AdminErrors
{
    /// <summary>Код отказа «цель — персонал» (AdminTargets): одинаков для менеджера и для действий над номером.</summary>
    public const string STAFF_FORBIDDEN = "users.staff_forbidden";

    /// <summary>Менеджер работает только с покупателями — как в боевом сервисе.</summary>
    public static Error StaffNotAllowed() =>
        Error.Authorization(STAFF_FORBIDDEN, "Менеджер работает только с покупателями.");

    /// <summary>
    /// Номер за сотрудника (у кого есть роли в приложении) админ не меняет: подконтрольный номер на чужом служебном аккаунте — это вход
    /// под ним по коду. Сотрудник меняет номер сам в кабинете; если нужно за него — это процедура вне сервиса (консоль Keycloak).
    /// </summary>
    public static Error StaffPhoneForbidden() =>
        Error.Authorization(
            STAFF_FORBIDDEN,
            "Номер сотрудника за него не меняется: это дало бы доступ к служебному аккаунту. Сотрудник меняет номер сам в кабинете («Настройки входа»); "
            + "если это невозможно — процедура вне сервиса: консоль Keycloak, по правилам безопасности вашей организации.");

    /// <summary>
    /// Защищённый владелец проекта (ADR 0035): другие админы не меняют его доступ — не блокируют, не закрывают доступ к приложению, не снимают роль,
    /// не сбрасывают пароль, второй фактор и способы входа, не завершают его сессии. Снимает защиту только тот, у кого есть доступ к серверу.
    /// </summary>
    /// <summary>Права управления — только рабочему аккаунту, привязанному ко входу сотрудников (19.5, ADR 0039).</summary>
    public static Error StaffOnlyRole() =>
        Error.Authorization(
            STAFF_ONLY_ROLE,
            "Роли с правами управления (роли, их выдача, учётные данные людей, способы входа, сервисы проекта) выдаются только рабочим аккаунтам — тем, кто входит в админку "
            + "через вход сотрудников. Обычному аккаунту проекта такую роль выдать нельзя: пригласите коллегу в рабочий аккаунт.");

    /// <summary>Во входе сотрудников роли не выдаются из админки: главный админ назначается только на сервере (19.7, ADR 0039).</summary>
    public static Error StaffRolesOnServer() =>
        Error.Authorization(
            STAFF_ROLES_ON_SERVER,
            "Во входе сотрудников права назначаются только на сервере: главный админ — командой scripts/project/main-admin.py. Права в проектах выдают админы проектов.");

    public static Error OwnerProtected() =>
        Error.Authorization(
            OWNER_PROTECTED,
            "Это защищённый владелец проекта или главный админ: другие админы не могут менять его доступ, блокировать его и сбрасывать ему пароль и второй фактор. "
            + "Защиту снимает только тот, у кого есть доступ к серверу (scripts/project/owner.py; у главного админа — scripts/project/main-admin.py).");

    /// <summary>Код отказа «защищённый владелец»: по нему интерфейс показывает понятное сообщение.</summary>
    public const string OWNER_PROTECTED = "users.owner_protected";
    public const string STAFF_ONLY_ROLE = "roles.staff_only";
    public const string STAFF_ROLES_ON_SERVER = "roles.staff_server_only";

    /// <summary>Свою учётную запись блокировать и разблокировать нельзя.</summary>
    public static Error SelfRestriction() =>
        Error.Authorization("users.self_restriction", "Нельзя заблокировать или разблокировать себя.");

    /// <summary>Свою роль менять нельзя: так админ не отнимет права у себя по ошибке.</summary>
    public static Error SelfRole() =>
        Error.Authorization("users.self_role", "Нельзя менять свою роль.");

    /// <summary>Роль выше собственных прав выдать или снять нельзя: в ней есть права, которых нет у меняющего.</summary>
    public static Error RoleAboveOwnRights(IEnumerable<string> permissions) =>
        Error.Authorization(
            "users.role_above_own_rights",
            "Нельзя выдать или снять роль с правами, которых нет у вас: " + string.Join(", ", permissions.Order(StringComparer.Ordinal)) + ".");

    /// <summary>Выдача admin — только после недавнего входа: украденная сессия не раздаст права.</summary>
    public static Error ReauthenticationRequired() =>
        Error.Authorization(
            "auth.reauthentication_required",
            "Подтвердите, что это вы: войдите заново (GET /auth/login?reauth=true) и повторите действие.");

    /// <summary>Свой пароль и 2FA — в личном кабинете, не через админку.</summary>
    public static Error SelfCredentials() =>
        Error.Authorization("users.self_credentials", "Свой пароль и 2FA меняются в «Настройках входа».");

    /// <summary>Свой номер и свои внешние входы — в личном кабинете, не через админку.</summary>
    public static Error SelfSignIn() =>
        Error.Authorization("users.self_sign_in", "Свой номер и внешние входы меняются в личном кабинете («Настройки входа»).");

    /// <summary>Номер меняли меньше суток назад — как у человека: не чаще раза в сутки.</summary>
    public static Error PhoneTooOften(DateTimeOffset nextAllowed) =>
        Error.Conflict(
            "users.phone_too_often",
            $"Номер меняли меньше суток назад: снова можно после {nextAllowed.UtcDateTime:yyyy-MM-dd HH:mm} UTC. "
            + "Если номер указали с ошибкой, повторите смену после этого времени; раньше не получится ни у поддержки, ни у самого человека в кабинете — лимит один.");

    /// <summary>Новый номер совпадает с нынешним.</summary>
    public static Error PhoneSame() =>
        Error.Conflict("users.phone_same", "Это уже нынешний номер пользователя.");

    /// <summary>
    /// Номер из страны, куда проект не отправляет коды (страны в «Вход и коды»): подтвердить такой номер нечем, и сам человек его не сменит тоже.
    /// </summary>
    public static Error PhoneCountryNotAllowed() =>
        Error.Conflict(
            "users.phone_country_not_allowed",
            "Номера этой страны проект не принимает: коды на них не отправляются. Страны меняются в «Вход и коды» → страны кодов.");

    /// <summary>Номер уже у другого аккаунта.</summary>
    public static Error PhoneTaken() =>
        Error.Conflict("users.phone_taken", "Этот номер уже занят другим аккаунтом.");

    /// <summary>У пользователя нет почты — ссылку на смену пароля отправить некуда.</summary>
    public static Error NoEmail() =>
        Error.Conflict("users.no_email", "У пользователя нет почты — ссылку на смену пароля отправить некуда.");

    /// <summary>Свой доступ к приложению закрывать нельзя.</summary>
    public static Error SelfAccess() =>
        Error.Authorization("users.self_access", "Нельзя менять свой доступ к приложению.");

    /// <summary>Нет права на это приложение: ни в токене (админ проекта), ни среди ролей в самом приложении.</summary>
    public static Error AppForbidden() =>
        Error.Authorization("apps.forbidden", "Нет права управлять этим приложением.");

    /// <summary>Нет такого приложения (или служебной учётке не дано право на его клиента).</summary>
    public static Error AppNotFound() =>
        Error.NotFound("apps.not_found", "Приложение не найдено.");

    /// <summary>Системное право объявлено кодом сервиса — его проверяет код; удалить нельзя.</summary>
    public static Error SystemPermission(string name) =>
        Error.Conflict("permissions.system", $"Право «{name}» объявлено кодом сервиса — удалить нельзя.");

    /// <summary>Усиление подтверждения ниже того, что объявило приложение: админ может только усилить (17.5).</summary>
    public static Error StepUpBelowDeclared(string name, string declared) =>
        Error.Conflict("apps.step_up_below_declared", $"Для права «{name}» приложение требует подтверждение «{declared}» — ниже опустить нельзя, можно только усилить.", "level");

    /// <summary>Это роль, а не право.</summary>
    public static Error NotPermission(string name) =>
        Error.Validation("permissions.not_permission", $"«{name}» — роль, а не право.", "name");

    /// <summary>Встроенную роль удалить нельзя.</summary>
    public static Error BuiltinRole(string name) =>
        Error.Conflict("roles.builtin", $"Роль «{name}» встроенная — удалить нельзя.");

    /// <summary>У admin нельзя забрать управление ролями — иначе управлять ими станет некому.</summary>
    public static Error RolesLockout() =>
        Error.Conflict("roles.lockout", "У роли admin нельзя убрать roles.manage — иначе управлять ролями станет некому.");

    /// <summary>Таких прав нет в каталоге приложения.</summary>
    public static Error UnknownPermissions(IEnumerable<string> names) =>
        Error.Validation("roles.unknown_permission", $"Нет таких прав: {string.Join(", ", names)}.", "permissions");

    /// <summary>Таких ролей нет в приложении.</summary>
    public static Error UnknownRoles(IEnumerable<string> names) =>
        Error.Validation("roles.unknown_role", $"Нет таких ролей: {string.Join(", ", names)}.", "roles");

    /// <summary>Это право, а не роль.</summary>
    public static Error NotRole(string name) =>
        Error.Validation("roles.not_role", $"«{name}» — право, а не роль.", "name");
}
