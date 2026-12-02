using System.Text.Json;
using AuthService.Contracts.Me;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Admin;
using AuthService.Core.Features.Security;
using AuthService.Core.Features.SignInMethods;
using AuthService.Domain.AuditLog;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Options;
using PlatformAuth;
using SharedKernel;

namespace AuthService.Core.Features.Me.DataExport;

/// <summary>
/// Выгрузка данных человека (15.2). Собирается только по ключу пользователя из токена: чужие данные в запрос не попадают
/// по построению (идентификатор нигде не принимается от клиента). Секреты не читаются вовсе: учётные данные берутся
/// через <see cref="UserCredential"/> (тип, подпись, дата), сессии — без токенов и идентификаторов. Любая часть не
/// собралась — вся выгрузка отказывает: файл «без раздела» ввёл бы человека в заблуждение о том, что о нём известно.
/// Об успешной выгрузке — запись в журнал аудита (без содержимого) и метрика.
/// </summary>
public sealed class DataExportHandler(
    IIdentityAdmin identityAdmin,
    SignInMethodsHandler signInMethods,
    LoginDevices devices,
    UserAppRoles userRoles,
    IAuditLog auditLog,
    AdminAudit audit,
    IOptions<JwtAuthenticationOptions> authentication,
    TimeProvider timeProvider)
{
    private const string LOGIN_NOTE = "События входа хранит сервер входа ограниченное время (по умолчанию 30 дней); более старые удалены.";

    private static readonly string[] _loginEventTypes = [LoginEventTypes.LOGIN, LoginEventTypes.LOGIN_ERROR, LoginEventTypes.LOGOUT];

    public async Task<Result<DataExportResponse, Error>> BuildAsync(Guid userId, string? currentSessionId, CancellationToken cancellationToken)
    {
        Result<DataExportResponse, Error> built;
        try
        {
            built = await CollectAsync(userId, currentSessionId, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AuthMetrics.DataExported(false);
            throw;
        }

        AuthMetrics.DataExported(built.IsSuccess);
        return built;
    }

    private async Task<Result<DataExportResponse, Error>> CollectAsync(Guid userId, string? currentSessionId, CancellationToken cancellationToken)
    {
        Result<IdentityUser, Error> user = await identityAdmin.GetUserAsync(userId, cancellationToken);
        if (user.IsFailure)
        {
            return user.Error;
        }

        Result<IReadOnlyList<LoginEvent>, Error> loaded = await identityAdmin.GetLoginEventsAsync(
            userId, _loginEventTypes, 0, DataExportContents.LOGIN_EVENTS_MAX, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error;
        }

        // Только свои: фильтр user Admin API уже отбирает их, проверка — на случай события другого человека или без пользователя.
        List<LoginEvent> events = [.. loaded.Value.Where(found => found.UserId == userId).OrderByDescending(found => found.Time)];

        Result<IReadOnlyList<IdentitySession>, Error> openSessions = await identityAdmin.GetSessionsAsync(userId, cancellationToken);
        if (openSessions.IsFailure)
        {
            return openSessions.Error;
        }

        IReadOnlyDictionary<string, string?> userAgents = await devices.GetUserAgentsAsync(
            userId,
            [
                .. events.Select(found => found.SessionId).Concat(openSessions.Value.Select(session => session.Id))
                    .OfType<string>().Distinct(StringComparer.Ordinal),
            ],
            cancellationToken);

        Result<DataExportSignIn, Error> signIn = await SignInAsync(user.Value, cancellationToken);
        if (signIn.IsFailure)
        {
            return signIn.Error;
        }

        Result<DataExportAccess, Error> access = await AccessAsync(user.Value, cancellationToken);
        if (access.IsFailure)
        {
            return access.Error;
        }

        DataExportAudit auditPart = await AuditAsync(userId, cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();

        DataExportResponse export = new(
            DataExportContents.SCHEMA_VERSION,
            now,
            userId,
            DataExportContents.About,
            ProfileOf(user.Value, events),
            signIn.Value,
            DevicesOf(events, openSessions.Value, userAgents),
            [.. openSessions.Value.Select(session => SessionOf(session, userAgents, currentSessionId))],
            new DataExportLoginHistory(
                LOGIN_NOTE,
                loaded.Value.Count >= DataExportContents.LOGIN_EVENTS_MAX,
                [.. events.Select(found => LoginEventOf(found, userAgents))]),
            string.IsNullOrWhiteSpace(user.Value.ConsentVersion)
                ? null
                : new DataExportConsent(user.Value.ConsentVersion, user.Value.ConsentAt, user.Value.ConsentChannel),
            access.Value,
            auditPart);

        // Запись о самом факте выгрузки — после сборки и без содержимого: в файл она не попадает, в следующую выгрузку — да.
        await audit.RecordAsync(AuditActions.USER_DATA_EXPORTED, user.Value, new { format = "json" }, cancellationToken);
        return export;
    }

    private static DataExportProfile ProfileOf(IdentityUser user, List<LoginEvent> events) =>
        new(
            user.Username,
            user.Phone,
            user.Email,
            user.EmailVerified,
            user.CreatedAt,
            events.Where(found => string.Equals(found.Type, LoginEventTypes.LOGIN, StringComparison.Ordinal)).Select(found => (DateTimeOffset?)found.Time).Max(),
            user.PhoneChangedAt,
            user.PreviousPhone,
            !user.Enabled,
            user.RestrictionReason,
            user.RestrictedAt,
            user.ActiveMode,
            !user.NewDeviceNoticesOff);

    private async Task<Result<DataExportSignIn, Error>> SignInAsync(IdentityUser user, CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<UserCredential>, Error> credentials = await identityAdmin.GetCredentialsAsync(user.Id, cancellationToken);
        if (credentials.IsFailure)
        {
            return credentials.Error;
        }

        Result<SignInMethodsResponse, Error> methods = await signInMethods.GetAsync(user.Id, cancellationToken);
        if (methods.IsFailure)
        {
            return methods.Error;
        }

        // Только тип, подпись и дата: идентификатор учётных данных (id в Keycloak) в файл не идёт.
        UserCredential? codes = credentials.Value
            .Where(credential => IsOf(credential, Credentials.RECOVERY_CODES))
            .MaxBy(credential => credential.CreatedAt);
        return new DataExportSignIn(
            [.. methods.Value.Methods.Select(method => new DataExportMethod(method.Method, method.Available, method.Enabled))],
            credentials.Value.Any(credential => IsOf(credential, Credentials.PASSWORD)),
            Of(credentials.Value, Credentials.OTP),
            Of(credentials.Value, Credentials.PASSKEY),
            codes is null ? null : new DataExportRecoveryCodes(codes.CreatedAt, codes.Remaining, codes.Total),
            methods.Value.LinkedProviders);
    }

    private static List<DataExportCredential> Of(IReadOnlyList<UserCredential> credentials, string type) =>
        [.. credentials.Where(credential => IsOf(credential, type)).OrderBy(credential => credential.CreatedAt).Select(credential => new DataExportCredential(credential.Label, credential.CreatedAt))];

    private static bool IsOf(UserCredential credential, string type) => string.Equals(credential.Type, type, StringComparison.Ordinal);

    // Устройства — по браузеру, записанному при входе: из событий входа и открытых сессий (старая сессия могла пережить срок хранения событий).
    private static List<DataExportDevice> DevicesOf(
        List<LoginEvent> events, IReadOnlyList<IdentitySession> sessions, IReadOnlyDictionary<string, string?> userAgents)
    {
        List<(string UserAgent, DateTimeOffset At)> seen = [];
        HashSet<string> fromEvents = new(StringComparer.Ordinal);
        foreach (LoginEvent login in events.Where(found => string.Equals(found.Type, LoginEventTypes.LOGIN, StringComparison.Ordinal) && found.SessionId is not null))
        {
            if (userAgents.GetValueOrDefault(login.SessionId!) is { Length: > 0 } agent)
            {
                seen.Add((agent, login.Time));
                fromEvents.Add(login.SessionId!);
            }
        }

        foreach (IdentitySession session in sessions.Where(session => !fromEvents.Contains(session.Id)))
        {
            if (userAgents.GetValueOrDefault(session.Id) is { Length: > 0 } agent)
            {
                seen.Add((agent, session.StartedAt));
            }
        }

        return
        [
            .. seen
                .GroupBy(item => item.UserAgent, StringComparer.Ordinal)
                .Select(group => new DataExportDevice(
                    DeviceLabels.FromUserAgent(group.Key), group.Key, group.Min(item => item.At), group.Max(item => item.At), group.Count()))
                .OrderByDescending(device => device.LastSeenAt),
        ];
    }

    private static DataExportSession SessionOf(IdentitySession session, IReadOnlyDictionary<string, string?> userAgents, string? currentSessionId) =>
        new(
            session.StartedAt,
            session.LastAccessAt,
            session.IpAddress,
            DeviceLabels.FromUserAgent(userAgents.GetValueOrDefault(session.Id)),
            session.Apps,
            string.Equals(session.Id, currentSessionId, StringComparison.Ordinal));

    private static DataExportLoginEvent LoginEventOf(LoginEvent found, IReadOnlyDictionary<string, string?> userAgents) =>
        new(
            found.Time,
            found.Type switch
            {
                LoginEventTypes.LOGIN => "login",
                LoginEventTypes.LOGIN_ERROR => "login_error",
                LoginEventTypes.LOGOUT => "logout",
                _ => found.Type.ToLowerInvariant(),
            },
            found.Error,
            found.IpAddress,
            found.ClientId,
            found.SessionId is { } session ? DeviceLabels.FromUserAgent(userAgents.GetValueOrDefault(session)) : null);

    // Приложения проекта и сервиса: у каждого — доступ, роли (режимы) и выбранный режим. Права внутри ролей не выгружаются — они следуют из ролей.
    private async Task<Result<DataExportAccess, Error>> AccessAsync(IdentityUser user, CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<AppAccessInfo>, Error> apps = await identityAdmin.GetAppAccessAsync(user.Id, cancellationToken);
        if (apps.IsFailure)
        {
            return apps.Error;
        }

        List<(string ClientId, string? Name, bool? HasAccess)> clients = [.. apps.Value.Select(app => (app.ClientId, app.Name, (bool?)app.HasAccess))];
        string audience = authentication.Value.Audience;
        if (!string.IsNullOrEmpty(audience) && !clients.Any(client => string.Equals(client.ClientId, audience, StringComparison.Ordinal)))
        {
            clients.Insert(0, (audience, null, null));
        }

        List<DataExportApp> result = [];
        foreach ((string clientId, string? name, bool? hasAccess) in clients)
        {
            Result<UserRoles, Error> roles = await userRoles.LoadAsync(user.Id, clientId, cancellationToken);
            // Клиент только для входа ролей не имеет (AppCatalog: для него NotFound) — у человека в нём ролей нет, это не сбой.
            if (roles.IsFailure && roles.Error.Type != ErrorType.NOT_FOUND)
            {
                return roles.Error;
            }

            IReadOnlyList<string> modes = roles.IsSuccess ? roles.Value.Modes : [];
            string? mode = string.Equals(clientId, audience, StringComparison.Ordinal)
                ? user.ActiveMode
                : user.AppModes?.GetValueOrDefault(clientId);
            result.Add(new DataExportApp(clientId, name, hasAccess ?? (roles.IsSuccess ? roles.Value.HasAccess : null) ?? true, modes, mode));
        }

        return new DataExportAccess(user.ActiveMode, result);
    }

    // Журнал аудита: что делали с аккаунтом (имя и id сотрудника не выгружаются — это чужие данные) и что делал сам человек над другими объектами (только вид действия).
    private async Task<DataExportAudit> AuditAsync(Guid userId, CancellationToken cancellationToken)
    {
        (List<AuditEntry> about, bool aboutTruncated) = await ReadAuditAsync(new AuditQuery(userId, null, null, null, null, 1, DataExportContents.AUDIT_PAGE_SIZE), cancellationToken);
        (List<AuditEntry> by, bool byTruncated) = await ReadAuditAsync(new AuditQuery(null, userId, null, null, null, 1, DataExportContents.AUDIT_PAGE_SIZE), cancellationToken);

        return new DataExportAudit(
            [.. about.Where(entry => entry.ObjectId == userId).Select(entry => AboutOf(entry, userId))],
            [.. by.Where(entry => entry.ObjectId != userId).Select(entry => new DataExportAuditBy(entry.OccurredAt, entry.Action, entry.ObjectType, entry.App))],
            aboutTruncated || byTruncated);
    }

    private async Task<(List<AuditEntry> Entries, bool Truncated)> ReadAuditAsync(AuditQuery first, CancellationToken cancellationToken)
    {
        List<AuditEntry> entries = [];
        AuditQuery query = first;
        while (true)
        {
            AuditPage page = await auditLog.SearchAsync(query, cancellationToken);
            entries.AddRange(page.Items);
            if (!page.HasMore)
            {
                return (entries, false);
            }

            if (entries.Count >= DataExportContents.AUDIT_ENTRIES_MAX)
            {
                return (entries, true);
            }

            query = query with { Page = query.Page + 1 };
        }
    }

    private static DataExportAuditAbout AboutOf(AuditEntry entry, Guid userId) =>
        new(entry.OccurredAt, entry.Action, entry.ActorId == userId ? "self" : "staff", entry.App, ChangesOf(entry.Changes));

    private static JsonElement? ChangesOf(string changes)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(changes);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
