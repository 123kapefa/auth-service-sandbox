using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.Core.Abstractions;

/// <summary>Администрирование пользователей на сервере входа (Keycloak Admin API) глазами сервиса.</summary>
public interface IIdentityAdmin
{
    /// <summary>Пользователь по id; нет такого — NotFound.</summary>
    Task<Result<IdentityUser, Error>> GetUserAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Поиск пользователей: подстрока в логине, почте, имени (как search Admin API Keycloak), по логину по возрастанию.
    /// search пустой — все. first — сколько пропустить, max — сколько вернуть.
    /// </summary>
    Task<Result<IReadOnlyList<IdentityUser>, Error>> SearchUsersAsync(
        string? search,
        int first,
        int max,
        CancellationToken cancellationToken);

    /// <summary>Пользователь по точному логину: почта (с «@») или логин-телефон цифрами; нет — null.</summary>
    Task<Result<IdentityUser?, Error>> FindUserExactAsync(string login, CancellationToken cancellationToken);

    /// <summary>
    /// Пользователи, которым роль клиента выдана напрямую (без ролей по умолчанию). Нет такого клиента или роли — NotFound.
    /// </summary>
    Task<Result<IReadOnlyList<IdentityUser>, Error>> GetRoleUsersAsync(
        string clientId,
        string roleName,
        int first,
        int max,
        CancellationToken cancellationToken);

    /// <summary>Клиенты, видимые служебной учётке (FGAP v2): clientId и название.</summary>
    Task<Result<IReadOnlyList<ClientInfo>, Error>> GetClientsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Роли пользователя в клиенте (приложении), выданные ему напрямую. Роли по умолчанию realm (customer)
    /// сюда не входят — они есть у всех.
    /// </summary>
    Task<Result<IReadOnlyList<string>, Error>> GetClientRolesAsync(Guid userId, string clientId, CancellationToken cancellationToken);

    /// <summary>
    /// Действующие роли пользователя в клиенте: выданные напрямую, по умолчанию realm (customer) и через составные роли —
    /// вместе с правами в их составе. Нет такого клиента или нет права на него — NotFound.
    /// </summary>
    Task<Result<IReadOnlyList<string>, Error>> GetEffectiveClientRolesAsync(Guid userId, string clientId, CancellationToken cancellationToken);

    /// <summary>
    /// Выдать и снять роли пользователя в клиенте (приложении). Служебной учётке нужно точечное право на этот клиент
    /// (view и map-roles в FGAP v2) — без доступа к остальным клиентам и их секретам.
    /// </summary>
    Task<UnitResult<Error>> SetClientRolesAsync(
        Guid userId,
        string clientId,
        IReadOnlyCollection<string> grant,
        IReadOnlyCollection<string> revoke,
        CancellationToken cancellationToken);

    /// <summary>
    /// Приложения, которыми можно управлять (клиенты с ролью access-denied, видимые служебной учётке),
    /// и открыт ли к ним доступ пользователю.
    /// </summary>
    Task<Result<IReadOnlyList<AppAccessInfo>, Error>> GetAppAccessAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// События входа Keycloak (хранятся realm, eventsExpiration): новые сверху. userId null — всех пользователей;
    /// types — какие (LOGIN, LOGIN_ERROR, LOGOUT…).
    /// </summary>
    Task<Result<IReadOnlyList<LoginEvent>, Error>> GetLoginEventsAsync(
        Guid? userId,
        IReadOnlyCollection<string> types,
        int first,
        int max,
        CancellationToken cancellationToken);

    /// <summary>
    /// Настройки событий входа realm (Keycloak хранит их сам: включены ли и сколько секунд хранятся, eventsExpiration). Сервис их только читает
    /// (страница «Хранение данных», 15.4): нужна роль view-events. Нет в источнике — недоступно.
    /// </summary>
    Task<Result<LoginEventsSettings, Error>> GetLoginEventsSettingsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Result.Failure<LoginEventsSettings, Error>(IdentityProviderErrors.Unavailable()));

    /// <summary>
    /// События администрирования Keycloak (admin-events, включены в realm): новые сверху. По ним сервис узнаёт, что пользователя создали или удалили не через него
    /// (консоль Keycloak). Нет в источнике — пусто.
    /// </summary>
    Task<Result<IReadOnlyList<AdminEvent>, Error>> GetAdminEventsAsync(
        IReadOnlyCollection<string> resourceTypes,
        IReadOnlyCollection<string> operationTypes,
        int first,
        int max,
        CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success<IReadOnlyList<AdminEvent>, Error>([]));

    /// <summary>
    /// Роли клиента приложения с атрибутами: и роли (kind=role), и права (kind=permission). Служебной учётке нужно
    /// точечное право на клиент (FGAP v2). Нет такого клиента или нет права на него — NotFound.
    /// </summary>
    Task<Result<IReadOnlyList<AppRole>, Error>> GetAppRolesAsync(string clientId, CancellationToken cancellationToken);

    /// <summary>
    /// То же, но мимо кэша каталога (13.7): для решений, которые потом записываются или выдают права (разбор объявленного каталога, выдача ролей, правка состава).
    /// Обычное чтение может отстать на срок кэша, если сообщение другой реплики не дошло.
    /// </summary>
    Task<Result<IReadOnlyList<AppRole>, Error>> GetAppRolesFreshAsync(string clientId, CancellationToken cancellationToken) => GetAppRolesAsync(clientId, cancellationToken);

    /// <summary>Создать роль клиента приложения (право или роль) с описанием и атрибутами. Уже есть — Conflict.</summary>
    Task<UnitResult<Error>> CreateAppRoleAsync(string clientId, AppRole role, CancellationToken cancellationToken);

    /// <summary>Обновить описание и атрибуты роли клиента приложения.</summary>
    Task<UnitResult<Error>> UpdateAppRoleAsync(string clientId, AppRole role, CancellationToken cancellationToken);

    /// <summary>Состав роли приложения: имена ролей (прав), которые в неё входят напрямую.</summary>
    Task<Result<IReadOnlyList<string>, Error>> GetRoleCompositesAsync(string clientId, string roleName, CancellationToken cancellationToken);

    /// <summary>Состав роли мимо кэша каталога (13.7): для решений о выдаче и правке прав; см. <see cref="GetAppRolesFreshAsync"/>.</summary>
    Task<Result<IReadOnlyList<string>, Error>> GetRoleCompositesFreshAsync(string clientId, string roleName, CancellationToken cancellationToken) =>
        GetRoleCompositesAsync(clientId, roleName, cancellationToken);

    /// <summary>Изменить состав роли: добавить и убрать роли (права) клиента приложения.</summary>
    Task<UnitResult<Error>> SetRoleCompositesAsync(
        string clientId,
        string roleName,
        IReadOnlyCollection<string> add,
        IReadOnlyCollection<string> remove,
        CancellationToken cancellationToken);

    /// <summary>Удалить роль клиента приложения; Keycloak убирает её и из составных ролей.</summary>
    Task<UnitResult<Error>> DeleteAppRoleAsync(string clientId, string name, CancellationToken cancellationToken);

    /// <summary>Типы учётных данных пользователя: password, otp, recovery-authn-codes, webauthn-passwordless…</summary>
    Task<Result<IReadOnlyList<string>, Error>> GetCredentialTypesAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Учётные данные пользователя без секретов: Id, тип, подпись, когда созданы (для кабинета).</summary>
    Task<Result<IReadOnlyList<UserCredential>, Error>> GetCredentialsAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Удалить учётные данные этих типов; вернуть, сколько удалено.</summary>
    Task<Result<int, Error>> RemoveCredentialsAsync(Guid userId, IReadOnlyCollection<string> types, CancellationToken cancellationToken);

    /// <summary>
    /// Письмо Keycloak со ссылкой на действия (UPDATE_PASSWORD…): почта realm (SMTP), ссылка живёт lifespan. Нет почты
    /// у пользователя — Conflict.
    /// </summary>
    Task<UnitResult<Error>> SendActionsEmailAsync(
        Guid userId,
        IReadOnlyCollection<string> actions,
        TimeSpan lifespan,
        CancellationToken cancellationToken);

    /// <summary>Задан ли пароль (пользователь мог войти только по коду).</summary>
    Task<Result<bool, Error>> HasPasswordAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Кто уже занимает номер (цифрами, как логин): логин-номер или атрибут phone с этим номером. Для проверки «номер занят» при смене номера за человека (16.2);
    /// пусто — свободен.
    /// </summary>
    Task<Result<IReadOnlyList<IdentityUser>, Error>> FindUsersByPhoneAsync(string login, CancellationToken cancellationToken);

    /// <summary>Изменить пользователя: включён ли он, логин и атрибуты (null — удалить). Остальное не меняется.</summary>
    Task<UnitResult<Error>> UpdateUserAsync(Guid userId, UserChanges changes, CancellationToken cancellationToken);

    /// <summary>Привязанные внешние входы пользователя (Яндекс ID, Госуслуги): алиасы провайдеров.</summary>
    Task<Result<IReadOnlyList<string>, Error>> GetLinkedProvidersAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Отвязать внешний вход: войти через этого провайдера в этот аккаунт больше нельзя (до новой привязки).</summary>
    Task<UnitResult<Error>> UnlinkProviderAsync(Guid userId, string provider, CancellationToken cancellationToken);

    /// <summary>Сессии пользователя на сервере входа: где и когда вошёл, в какие приложения.</summary>
    Task<Result<IReadOnlyList<IdentitySession>, Error>> GetSessionsAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Завершить одну сессию: её refresh-токены и SSO больше не работают, остальные сессии — да.</summary>
    Task<UnitResult<Error>> DeleteSessionAsync(string sessionId, CancellationToken cancellationToken);

    /// <summary>Завершить все сессии пользователя: refresh-токены и SSO больше не работают.</summary>
    Task<UnitResult<Error>> LogoutUserAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Удалить пользователя совсем (удаление аккаунта по запросу человека, 15.3): вместе с учётными данными, сессиями, атрибутами (в том числе согласием)
    /// и ролями. Нет такого пользователя — NotFound (повтор после сбоя).
    /// </summary>
    Task<UnitResult<Error>> DeleteUserAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Создать человека (первичная настройка, 16.1.1): включённого, без пароля и ролей. Логин или почта уже заняты — Conflict
    /// (<see cref="IdentityProviderErrors.UserExists"/>). Возвращает id.
    /// </summary>
    Task<Result<Guid, Error>> CreateUserAsync(NewUser user, CancellationToken cancellationToken);

    /// <summary>
    /// Задать постоянный пароль (не временный: человека не просят сменить его при входе). Политика пароля проекта (длина, базы утечек) применяется
    /// сервером входа: не прошёл — Validation (<see cref="IdentityProviderErrors.PasswordRejected"/>).
    /// </summary>
    Task<UnitResult<Error>> SetPasswordAsync(Guid userId, string password, CancellationToken cancellationToken);
}

/// <summary>Новый человек (первичная настройка).</summary>
/// <param name="Username">Логин: номер цифрами или почта строчными.</param>
/// <param name="Email">Почта, если есть.</param>
/// <param name="EmailVerified">Почта подтверждена.</param>
/// <param name="Attributes">Атрибуты: телефон с «+» (<c>phone</c>), режим (<c>active_mode</c>), метка владельца и т. п.</param>
public sealed record NewUser(string Username, string? Email, bool EmailVerified, IReadOnlyDictionary<string, string> Attributes);

/// <summary>Что поменять у пользователя.</summary>
/// <param name="Enabled">Включить или выключить (null — не трогать).</param>
/// <param name="Attributes">Атрибуты: значение — записать, null — удалить.</param>
/// <param name="Username">Новый логин (null — не трогать): у входа по номеру логин — сам номер цифрами, он меняется вместе с номером (16.2).</param>
public sealed record UserChanges(bool? Enabled, IReadOnlyDictionary<string, string?> Attributes, string? Username = null);

/// <summary>Пользователь сервера входа.</summary>
/// <param name="Id">Id пользователя (sub в токене).</param>
/// <param name="Username">Логин: номер цифрами или почта.</param>
/// <param name="Email">Почта, если есть.</param>
/// <param name="Phone">Телефон с «+», если есть.</param>
/// <param name="ActiveMode">Активный режим.</param>
/// <param name="Enabled">false — заблокирован.</param>
/// <param name="CreatedAt">Когда создан.</param>
/// <param name="RestrictionReason">Причина блокировки, если указана.</param>
/// <param name="RestrictedAt">Когда заблокирован.</param>
/// <param name="AppModes">Активные режимы в других приложениях: clientId → режим (атрибуты active_mode.{clientId}).</param>
/// <param name="EmailVerified">Почта подтверждена (письмом со ссылкой).</param>
/// <param name="DisabledSignInMethods">Выключенные способы входа — значение атрибута как есть (через запятую).</param>
/// <param name="PhoneChangedAt">Когда человек сам сменил номер (10.5; действие Keycloak platform-update-phone).</param>
/// <param name="PreviousPhone">Номер до той смены, с «+».</param>
/// <param name="ConsentVersion">Версия согласия на обработку данных (атрибут platform.consent.version, пишет плагин).</param>
/// <param name="ConsentAt">Когда согласился (platform.consent.at).</param>
/// <param name="ConsentChannel">Способ входа, при котором согласился (platform.consent.channel).</param>
/// <param name="OwnerProtected">Защищённый владелец проекта (атрибут platform.owner = protected): другие админы не могут менять его доступ и удалять.</param>
/// <param name="NewDeviceNoticesOff">Человек выключил уведомления о входе с нового устройства (атрибут new_device_notices = off, 17.2); по умолчанию включены.</param>
public sealed record IdentityUser(
    Guid Id,
    string Username,
    string? Email,
    string? Phone,
    string? ActiveMode,
    bool Enabled,
    DateTimeOffset CreatedAt,
    string? RestrictionReason = null,
    DateTimeOffset? RestrictedAt = null,
    IReadOnlyDictionary<string, string>? AppModes = null,
    bool EmailVerified = false,
    string? DisabledSignInMethods = null,
    DateTimeOffset? PhoneChangedAt = null,
    string? PreviousPhone = null,
    string? ConsentVersion = null,
    DateTimeOffset? ConsentAt = null,
    string? ConsentChannel = null,
    bool NewDeviceNoticesOff = false,
    bool OwnerProtected = false, // защищённый владелец (ADR 0035) или главный админ (ADR 0039): из админки не ограничивается
    string? StaffEmail = null,
    bool StaffEmailVerified = false,
    string? StaffPhone = null);

/// <summary>Сессия пользователя на сервере входа.</summary>
/// <param name="Id">Id сессии (claim sid в токенах этой сессии).</param>
/// <param name="IpAddress">IP, с которого вошли.</param>
/// <param name="StartedAt">Когда вошли.</param>
/// <param name="LastAccessAt">Последняя активность (вход или refresh).</param>
/// <param name="Apps">Приложения (clientId), в которых открыта сессия.</param>
public sealed record IdentitySession(
    string Id,
    string? IpAddress,
    DateTimeOffset StartedAt,
    DateTimeOffset LastAccessAt,
    IReadOnlyList<string> Apps);

/// <summary>Событие входа на сервере входа.</summary>
/// <param name="Time">Когда.</param>
/// <param name="Type">LOGIN, LOGIN_ERROR, LOGOUT…</param>
/// <param name="UserId">Кто (у неудачного входа с неизвестным логином — null).</param>
/// <param name="IpAddress">С какого IP.</param>
/// <param name="ClientId">В какое приложение.</param>
/// <param name="Error">Причина ошибки (invalid_user_credentials, user_disabled…).</param>
/// <param name="Username">Логин, если Keycloak его записал.</param>
/// <param name="SessionId">Сессия (у LOGIN — начатая этим входом; у ошибки входа — null).</param>
/// <param name="Details">Подробности события, как их записал Keycloak (у UPDATE_EMAIL — previous_email и updated_email).</param>
public sealed record LoginEvent(
    DateTimeOffset Time,
    string Type,
    Guid? UserId,
    string? IpAddress,
    string? ClientId,
    string? Error,
    string? Username,
    string? SessionId = null,
    IReadOnlyDictionary<string, string>? Details = null);

/// <summary>Настройки хранения событий входа в realm Keycloak.</summary>
/// <param name="Enabled">Журнал событий входа включён.</param>
/// <param name="ExpirationSeconds">Через сколько секунд Keycloak удаляет события; null или 0 — не удаляет.</param>
public sealed record LoginEventsSettings(bool Enabled, long? ExpirationSeconds);

/// <summary>Событие администрирования Keycloak (журнал admin-events): кто-то создал, изменил или удалил объект realm.</summary>
/// <param name="Time">Когда.</param>
/// <param name="OperationType">CREATE, UPDATE, DELETE, ACTION.</param>
/// <param name="ResourceType">USER, CLIENT, REALM_ROLE…</param>
/// <param name="ResourcePath">Путь объекта: users/{id}.</param>
public sealed record AdminEvent(DateTimeOffset Time, string OperationType, string ResourceType, string ResourcePath);

/// <summary>Типы событий входа Keycloak, которые показывает журнал.</summary>
public static class LoginEventTypes
{
    public const string LOGIN = "LOGIN";
    public const string LOGIN_ERROR = "LOGIN_ERROR";
    public const string LOGOUT = "LOGOUT";

    /// <summary>Обязательное действие плагина (согласие на обработку данных — деталь custom_required_action=platform-consent).</summary>
    public const string CUSTOM_REQUIRED_ACTION = "CUSTOM_REQUIRED_ACTION";

    /// <summary>Ошибка обязательного действия; у отказа от согласия — error=rejected_by_user и consent_declined=true.</summary>
    public const string CUSTOM_REQUIRED_ACTION_ERROR = "CUSTOM_REQUIRED_ACTION_ERROR";

    public static IReadOnlyCollection<string> All { get; } = [LOGIN, LOGIN_ERROR, LOGOUT];
}

/// <summary>Роль клиента приложения: роль (режим) или право.</summary>
/// <param name="Id">Id роли в Keycloak (null — ещё не создана).</param>
/// <param name="Name">Имя: manager, users.view…</param>
/// <param name="Description">Описание для админки.</param>
/// <param name="Kind">AppRoleKinds: role или permission.</param>
/// <param name="Source">Откуда право: code (константа в коде сервиса) или admin (создано в админке).</param>
/// <param name="Builtin">Встроенная роль — защищена от удаления.</param>
/// <param name="Version">Версия состава роли (меняется с составом) — в токене mode_version; null — не менялась.</param>
/// <param name="StepUp">Право: подтверждение, объявленное кодом приложения (StepUpLevels); null — не объявлено.</param>
/// <param name="StepUpAdmin">Право: подтверждение, выставленное админом проекта (усиление); null — не выставлено.</param>
public sealed record AppRole(
    Guid? Id, string Name, string? Description, string Kind, string? Source, bool Builtin, long? Version = null, string? StepUp = null, string? StepUpAdmin = null)
{
    /// <summary>Итоговый уровень права: максимум из объявленного кодом и выставленного админом.</summary>
    public string EffectiveStepUp => AuthService.Contracts.Services.StepUpLevels.Max(StepUp, StepUpAdmin);
}

/// <summary>Атрибуты ролей клиента приложения в Keycloak.</summary>
public static class AppRoleKinds
{
    public const string ATTRIBUTE_KIND = "kind";
    public const string ATTRIBUTE_SOURCE = "source";
    public const string ATTRIBUTE_BUILTIN = "builtin";
    public const string ATTRIBUTE_VERSION = "version";

    /// <summary>Право: подтверждение, объявленное кодом приложения (none, recent, second-factor).</summary>
    public const string ATTRIBUTE_STEP_UP = "stepUp";

    /// <summary>Право: подтверждение, выставленное админом проекта; итог — максимум из двух (читает плагин входа).</summary>
    public const string ATTRIBUTE_STEP_UP_ADMIN = "stepUpAdmin";

    public const string ROLE = "role";
    public const string PERMISSION = "permission";

    public const string SOURCE_CODE = "code";
    public const string SOURCE_ADMIN = "admin";
}

/// <summary>Типы учётных данных Keycloak и действия из письма.</summary>
public static class Credentials
{
    public const string PASSWORD = "password";
    public const string OTP = "otp";
    public const string RECOVERY_CODES = "recovery-authn-codes";

    /// <summary>Ключ доступа (passkey) — вход без пароля.</summary>
    public const string PASSKEY = "webauthn-passwordless";

    /// <summary>Вторые факторы: OTP и коды восстановления (ключ доступа — способ входа, не 2FA).</summary>
    public static IReadOnlyList<string> TwoFactor { get; } = [OTP, RECOVERY_CODES];

    /// <summary>Действие из письма: задать новый пароль.</summary>
    public const string UPDATE_PASSWORD = "UPDATE_PASSWORD";
}

/// <summary>Учётные данные пользователя на сервере входа — без секретов.</summary>
/// <param name="Id">Id учётных данных (для удаления).</param>
/// <param name="Type">Тип: password, otp, recovery-authn-codes, webauthn-passwordless…</param>
/// <param name="Label">Подпись, которую дал пользователь (название приложения или устройства).</param>
/// <param name="CreatedAt">Когда созданы.</param>
/// <param name="Remaining">Коды восстановления: сколько неиспользованных.</param>
/// <param name="Total">Коды восстановления: сколько всего выдано.</param>
public sealed record UserCredential(
    string Id,
    string Type,
    string? Label,
    DateTimeOffset CreatedAt,
    int? Remaining = null,
    int? Total = null);

/// <summary>Клиент Keycloak: clientId и название.</summary>
public sealed record ClientInfo(string ClientId, string? Name);

/// <summary>Приложение и доступ к нему пользователя.</summary>
/// <param name="ClientId">Клиент приложения в Keycloak.</param>
/// <param name="Name">Название клиента.</param>
/// <param name="HasAccess">false — доступ закрыт (роль access-denied клиента).</param>
public sealed record AppAccessInfo(string ClientId, string? Name, bool HasAccess);

/// <summary>Роль клиента приложения «доступ закрыт»: кому выдана — тот в это приложение не входит.</summary>
public static class AppRoles
{
    public const string ACCESS_DENIED = "access-denied";
}

/// <summary>Атрибуты пользователя, которые ведёт сервис (кроме phone и active_mode из контракта токена).</summary>
public static class UserAttributes
{
    /// <summary>
    /// Метка защищённого владельца проекта (ADR 0035): первый админ, созданный первичной настройкой с галочкой «защитить владельца». Другие админы через сервис
    /// не могут его удалить, заблокировать, лишить роли и сбросить ему пароль и второй фактор. Пишет только первичная настройка; снять — на сервере
    /// (scripts/project/owner.py), из админки поставить и снять нельзя.
    /// </summary>
    public const string OWNER = "platform.owner";

    /// <summary>Значение <see cref="OWNER"/>: владелец защищён.</summary>
    public const string OWNER_PROTECTED = "protected";

    /// <summary>
    /// Метка главного админа на рабочем аккаунте в realm <c>staff</c> (19.3, ADR 0039): «true». Проект превращает её в роль админа проекта при каждом входе
    /// сотрудников. Ставят и снимают только на сервере (scripts/project/main-admin.py) и первичная настройка; из админки — нельзя.
    /// </summary>
    public const string MAIN_ADMIN = "main_admin";

    /// <summary>
    /// Подтверждённые адрес и номер рабочего аккаунта (19.6): их пишет в аккаунт проекта только вход сотрудников (синхронизация провайдера staff при каждом входе, значения —
    /// из подписанного токена staff). Приглашение коллеги принимается по ним, а не по почте и номеру самого аккаунта проекта. Из админки и самим человеком не меняются.
    /// </summary>
    public const string STAFF_EMAIL = "staff_email";

    public const string STAFF_EMAIL_VERIFIED = "staff_email_verified";
    public const string STAFF_PHONE = "staff_phone";

    public const string RESTRICTION_REASON = "restriction_reason";
    public const string RESTRICTED_AT = "restricted_at";

    /// <summary>
    /// Выключенные человеком способы входа (password, phone-code, email-code через запятую). Пишет только сервис;
    /// плагин Keycloak по нему не пускает (SignInMethods).
    /// </summary>
    public const string DISABLED_SIGN_IN_METHODS = "disabled_sign_in_methods";

    /// <summary>Когда человек сам сменил номер и какой был до того — пишет плагин Keycloak (UpdatePhoneAction).</summary>
    public const string PHONE_CHANGED_AT = "phone_changed_at";

    public const string PHONE_PREVIOUS = "phone_previous";

    /// <summary>Согласие на обработку данных — пишет плагин Keycloak: версия, когда (ISO) и способ входа.</summary>
    public const string CONSENT_VERSION = "platform.consent.version";

    public const string CONSENT_AT = "platform.consent.at";
    public const string CONSENT_CHANNEL = "platform.consent.channel";

    /// <summary>
    /// Уведомления о входе с нового устройства (17.2): значение <see cref="NEW_DEVICE_NOTICES_OFF"/> — человек выключил их в кабинете; атрибута нет — включены.
    /// Пишет только сервис, из кабинета (PUT /me/notifications).
    /// </summary>
    public const string NEW_DEVICE_NOTICES = "new_device_notices";

    public const string NEW_DEVICE_NOTICES_OFF = "off";

    /// <summary>Версия доступа: меняется со сменой ролей — в токене access_version.</summary>
    public const string ACCESS_VERSION = "access_version";

    /// <summary>Режим в другом приложении — атрибут active_mode.{clientId} (маппер ролей этого приложения, mode.attribute).</summary>
    public const string APP_MODE_PREFIX = "active_mode.";

    public static string AppModeOf(string clientId) => APP_MODE_PREFIX + clientId;
}
