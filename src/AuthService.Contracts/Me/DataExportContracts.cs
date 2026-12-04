using System.Text.Json;

namespace AuthService.Contracts.Me;

/// <summary>
/// Выгрузка данных человека (152-ФЗ, 15.2): один JSON-файл со всем, что сервис знает о человеке, кроме секретов. Файл —
/// не конверт ответа: он остаётся у человека как документ, поэтому поля читаются без обёртки.
/// </summary>
/// <param name="SchemaVersion">Версия формата файла: меняется, когда поле меняет смысл или исчезает.</param>
/// <param name="GeneratedAt">Когда выгрузка собрана (UTC).</param>
/// <param name="UserId">Идентификатор человека.</param>
/// <param name="About">Что входит в файл и что не входит — с причинами.</param>
/// <param name="Profile">Профиль.</param>
/// <param name="SignIn">Способы входа (без секретов).</param>
/// <param name="Devices">Устройства, с которых входили.</param>
/// <param name="Sessions">Сессии, открытые сейчас (без идентификаторов и токенов).</param>
/// <param name="LoginHistory">События входа за срок хранения на сервере входа.</param>
/// <param name="Consent">Согласие на обработку данных; null — не давал.</param>
/// <param name="Access">Приложения, режимы и роли.</param>
/// <param name="AuditLog">Записи журнала аудита о человеке и его действиях.</param>
public sealed record DataExportResponse(
    int SchemaVersion,
    DateTimeOffset GeneratedAt,
    Guid UserId,
    DataExportAbout About,
    DataExportProfile Profile,
    DataExportSignIn SignIn,
    IReadOnlyList<DataExportDevice> Devices,
    IReadOnlyList<DataExportSession> Sessions,
    DataExportLoginHistory LoginHistory,
    DataExportConsent? Consent,
    DataExportAccess Access,
    DataExportAudit AuditLog);

/// <summary>Состав файла словами: самодокументируемая выгрузка.</summary>
/// <param name="Included">Разделы файла.</param>
/// <param name="Excluded">Что в файл не попадает и почему.</param>
public sealed record DataExportAbout(IReadOnlyList<DataExportIncluded> Included, IReadOnlyList<DataExportExcluded> Excluded);

/// <summary>Раздел файла.</summary>
/// <param name="Section">Имя поля в файле.</param>
/// <param name="Description">Что в нём.</param>
public sealed record DataExportIncluded(string Section, string Description);

/// <summary>Что не входит в файл.</summary>
/// <param name="Item">Что именно.</param>
/// <param name="Reason">Почему.</param>
public sealed record DataExportExcluded(string Item, string Reason);

/// <summary>Профиль: что человек указал и когда учётная запись создана и использовалась. NewDeviceNotices — настройка уведомлений о входе с нового устройства (17.2).</summary>
public sealed record DataExportProfile(
    string Login,
    string? Phone,
    string? Email,
    bool EmailVerified,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastLoginAt,
    DateTimeOffset? PhoneChangedAt,
    string? PreviousPhone,
    bool Blocked,
    string? BlockReason,
    DateTimeOffset? BlockedAt,
    string? ActiveMode,
    bool NewDeviceNotices = true);

/// <summary>Способы входа: что включено и какие ключи подключены — только тип, подпись и дата.</summary>
/// <param name="Methods">Пароль, код на телефон, код на почту: есть ли и включён ли.</param>
/// <param name="HasPassword">Пароль задан (сам пароль и его хеш не выгружаются).</param>
/// <param name="Authenticators">Приложения-аутентификаторы (второй шаг).</param>
/// <param name="Passkeys">Ключи доступа.</param>
/// <param name="RecoveryCodes">Коды восстановления: когда созданы и сколько осталось (сами коды не выгружаются).</param>
/// <param name="LinkedProviders">Привязанные внешние входы: yandex, esia.</param>
public sealed record DataExportSignIn(
    IReadOnlyList<DataExportMethod> Methods,
    bool HasPassword,
    IReadOnlyList<DataExportCredential> Authenticators,
    IReadOnlyList<DataExportCredential> Passkeys,
    DataExportRecoveryCodes? RecoveryCodes,
    IReadOnlyList<string> LinkedProviders);

/// <summary>Способ входа: password, phone-code, email-code.</summary>
public sealed record DataExportMethod(string Method, bool Available, bool Enabled);

/// <summary>Подключённое приложение или ключ: подпись и дата.</summary>
public sealed record DataExportCredential(string? Label, DateTimeOffset CreatedAt);

/// <summary>Коды восстановления без самих кодов.</summary>
public sealed record DataExportRecoveryCodes(DateTimeOffset CreatedAt, int? Remaining, int? Total);

/// <summary>Устройство: браузер, с которого входили, — по записи сервиса при входе.</summary>
/// <param name="DeviceLabel">«Chrome · macOS».</param>
/// <param name="UserAgent">Строка браузера, как её записал сервис.</param>
/// <param name="FirstSeenAt">Первый вход с этого устройства за срок хранения событий.</param>
/// <param name="LastSeenAt">Последний вход.</param>
/// <param name="Logins">Сколько входов.</param>
public sealed record DataExportDevice(string? DeviceLabel, string UserAgent, DateTimeOffset FirstSeenAt, DateTimeOffset LastSeenAt, int Logins);

/// <summary>Открытая сессия.</summary>
public sealed record DataExportSession(
    DateTimeOffset StartedAt,
    DateTimeOffset LastAccessAt,
    string? IpAddress,
    string? DeviceLabel,
    IReadOnlyList<string> Apps,
    bool IsCurrent);

/// <summary>События входа.</summary>
/// <param name="Note">Какой срок доступен.</param>
/// <param name="Truncated">Событий больше, чем влезло, — выгружены самые новые.</param>
/// <param name="Items">События, новые сверху.</param>
public sealed record DataExportLoginHistory(string Note, bool Truncated, IReadOnlyList<DataExportLoginEvent> Items);

/// <summary>Событие входа: login, login_error или logout.</summary>
public sealed record DataExportLoginEvent(DateTimeOffset Time, string Type, string? Error, string? IpAddress, string? ClientId, string? DeviceLabel);

/// <summary>Согласие на обработку данных.</summary>
public sealed record DataExportConsent(string Version, DateTimeOffset? GivenAt, string? Channel);

/// <summary>Доступ: активный режим и приложения.</summary>
public sealed record DataExportAccess(string? ActiveMode, IReadOnlyList<DataExportApp> Apps);

/// <summary>Приложение проекта: открыт ли доступ, роли и выбранный режим.</summary>
public sealed record DataExportApp(string ClientId, string? Name, bool HasAccess, IReadOnlyList<string> Roles, string? ActiveMode);

/// <summary>Журнал аудита: записи о человеке и о его собственных действиях.</summary>
/// <param name="AboutYou">Действия над вашим аккаунтом (кто сделал — вы или сотрудник; имя сотрудника не выгружается).</param>
/// <param name="ByYou">Ваши действия над другими объектами — без данных этих объектов.</param>
/// <param name="Truncated">Записей больше, чем влезло, — выгружены самые новые.</param>
public sealed record DataExportAudit(IReadOnlyList<DataExportAuditAbout> AboutYou, IReadOnlyList<DataExportAuditBy> ByYou, bool Truncated);

/// <summary>Запись о действии над аккаунтом человека.</summary>
/// <param name="PerformedBy">self — сам человек; staff — сотрудник проекта.</param>
/// <param name="Changes">Что изменилось (JSON записи); null — не разобрать.</param>
public sealed record DataExportAuditAbout(DateTimeOffset Time, string Action, string PerformedBy, string? App, JsonElement? Changes);

/// <summary>Запись о действии человека над другим объектом.</summary>
public sealed record DataExportAuditBy(DateTimeOffset Time, string Action, string ObjectType, string? App);
