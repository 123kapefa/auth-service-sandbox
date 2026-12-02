using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using AuthService.Core;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Me.DataExport;
using AuthService.Domain.AuditLog;
using AuthService.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using PlatformAuth;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// 15.2: выгрузка данных человека (GET /me/data-export). Состав файла, отсутствие секретов и чужих данных, заголовки файла,
/// журнал аудита, метрика, лимит частоты и единый формат ошибки — с подставным Admin API, журналом и устройствами в памяти.
/// </summary>
public sealed partial class DataExportTests : IClassFixture<AuthServiceWebFactory>
{
    private const string CURRENT = "s-current";
    private const string PATH = "/me/data-export";
    private const string MAC_CHROME = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36";
    private const string IPHONE_SAFARI = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_6 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.6 Mobile/15E148 Safari/604.1";

    // Значения, которых в файле быть не должно: секреты и чужое. Кладутся туда, откуда выгрузка читает данные.
    private const string SECRET_CREDENTIAL_ID = "credential-id-SECRET-1";
    private const string SECRET_CODE = "SECRET-LOGIN-CODE-482913";
    private const string SECRET_TOKEN = "SECRET-REFRESH-TOKEN-xyz";
    private const string SECRET_SESSION = "s-SECRET-OLD-SESSION";
    private const string STAFF_NAME = "Сотрудник-Иванов";

    private static readonly DateTimeOffset _created = DateTimeOffset.Parse("2026-10-01T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    private readonly AuthServiceWebFactory _factory;
    private readonly FakeIdentityAdmin _keycloak;

    public DataExportTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        _keycloak = factory.IdentityAdmin;
        _keycloak.Reset();
        factory.AuditLog.Reset();
        factory.LoginDevices.Reset();
        factory.Revocations.Reset();
        factory.SignIn.Reset();
        _keycloak.Add(TestUser.Customer, [], email: "customer@sandbox.test", emailVerified: true);
        _keycloak.Add(TestUser.AdminInAdminMode, [AuthModes.ADMIN], email: "admin-private@sandbox.test");
        _keycloak.AddSession(TestUser.Customer, CURRENT, "sandbox-bff");
        _keycloak.AddSession(TestUser.Customer, "s-phone", "sandbox-bff");
        _keycloak.AddSession(TestUser.AdminInAdminMode, "s-admin", "sandbox-bff");
    }

    [Fact]
    public async Task Export_Headers_AttachmentNoStoreJson_NamedWithDate()
    {
        using HttpResponseMessage response = await GetAsync(TestUser.Customer);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Matches(@"^my-data-\d{4}-\d{2}-\d{2}\.json$", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
    }

    [Fact]
    public async Task Export_Contains_AllSectionsOfOwnData()
    {
        SeedCustomer();

        JsonElement file = await FileAsync(await GetAsync(TestUser.Customer));

        Assert.Equal(1, file.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(TestUser.Customer.Id, file.GetProperty("userId").GetGuid());

        JsonElement profile = file.GetProperty("profile");
        Assert.Equal(TestUser.Customer.Phone, profile.GetProperty("phone").GetString());
        Assert.Equal("customer@sandbox.test", profile.GetProperty("email").GetString());
        Assert.True(profile.GetProperty("emailVerified").GetBoolean());
        Assert.False(profile.GetProperty("blocked").GetBoolean());
        Assert.Equal(_lastLogin, profile.GetProperty("lastLoginAt").GetDateTimeOffset());

        JsonElement signIn = file.GetProperty("signIn");
        Assert.True(signIn.GetProperty("hasPassword").GetBoolean());
        Assert.Equal(["password", "phone-code", "email-code"], signIn.GetProperty("methods").EnumerateArray().Select(item => item.GetProperty("method").GetString()!));
        Assert.Equal("Google Authenticator", Assert.Single(signIn.GetProperty("authenticators").EnumerateArray()).GetProperty("label").GetString());
        Assert.Equal("MacBook", Assert.Single(signIn.GetProperty("passkeys").EnumerateArray()).GetProperty("label").GetString());
        Assert.Equal(8, signIn.GetProperty("recoveryCodes").GetProperty("remaining").GetInt32());
        Assert.Equal(["yandex"], signIn.GetProperty("linkedProviders").EnumerateArray().Select(item => item.GetString()!));

        Assert.Equal(
            ["Chrome · macOS:1", "Safari · iPhone:1"],
            file.GetProperty("devices").EnumerateArray().Select(item => $"{item.GetProperty("deviceLabel").GetString()}:{item.GetProperty("logins").GetInt32()}").Order(StringComparer.Ordinal));
        Assert.Equal(2, file.GetProperty("sessions").GetArrayLength());
        Assert.Equal(1, file.GetProperty("sessions").EnumerateArray().Count(item => item.GetProperty("isCurrent").GetBoolean()));

        JsonElement history = file.GetProperty("loginHistory");
        Assert.Equal(["login", "login_error", "logout", "login"], history.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("type").GetString()!));
        Assert.Equal("10.0.0.1", history.GetProperty("items")[0].GetProperty("ipAddress").GetString());
        Assert.Equal("invalid_user_credentials", history.GetProperty("items")[1].GetProperty("error").GetString());
        Assert.False(history.GetProperty("truncated").GetBoolean());

        JsonElement consent = file.GetProperty("consent");
        Assert.Equal("2026-10-01", consent.GetProperty("version").GetString());
        Assert.Equal("phone-code", consent.GetProperty("channel").GetString());

        JsonElement apps = file.GetProperty("access").GetProperty("apps");
        JsonElement manager1c = apps.EnumerateArray().Single(item => item.GetProperty("clientId").GetString() == FakeIdentityAdmin.MANAGER_1C);
        Assert.Equal(["operator"], manager1c.GetProperty("roles").EnumerateArray().Select(item => item.GetString()!));
        Assert.True(manager1c.GetProperty("hasAccess").GetBoolean());
        Assert.Contains(apps.EnumerateArray(), item => item.GetProperty("clientId").GetString() == AuthServiceWebFactory.AUDIENCE);

        JsonElement audit = file.GetProperty("auditLog");
        JsonElement about = audit.GetProperty("aboutYou");
        Assert.Equal(["self", "staff"], about.EnumerateArray().Select(item => item.GetProperty("performedBy").GetString()!).Order(StringComparer.Ordinal));
        Assert.Equal(
            "UserRestrictionChanged",
            about.EnumerateArray().Single(item => item.GetProperty("performedBy").GetString() == "staff").GetProperty("action").GetString());
        JsonElement byYou = Assert.Single(audit.GetProperty("byYou").EnumerateArray());
        Assert.Equal("role", byYou.GetProperty("objectType").GetString());
        Assert.Equal("RoleCreated", byYou.GetProperty("action").GetString());
        Assert.DoesNotContain("secret-role-name", file.GetRawText(), StringComparison.Ordinal); // имя чужого объекта в файл не идёт
    }

    [Fact]
    public async Task Export_NoSecrets_NoTokensNoIdsNoCredentialIdentifiers()
    {
        SeedCustomer();
        using HttpClient client = _factory.CreateClientFor(TestUser.Customer, sessionId: CURRENT);
        string token = client.DefaultRequestHeaders.Authorization!.Parameter!;

        string text = await (await client.GetAsync(new Uri(PATH, UriKind.Relative))).Content.ReadAsStringAsync();

        // Значения: идентификатор учётных данных, коды, токены и id сессий лежали в данных, откуда читает выгрузка.
        foreach (string secret in new[] { SECRET_CREDENTIAL_ID, SECRET_CODE, SECRET_TOKEN, SECRET_SESSION, CURRENT, "s-phone", token })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }

        // Имена: ни в одном объекте файла нет полей с секретами и идентификаторами сессий и учётных данных.
        using JsonDocument document = JsonDocument.Parse(text);
        string[] forbidden = ["password", "hash", "secret", "token", "sessionid", "credentialid", "publickey", "signingkey", "otp"];
        string[] allowed = ["hasPassword", "recoveryCodes"]; // факт «пароль задан» и «когда созданы коды, сколько осталось» — сами значения не выгружаются
        foreach (string name in PropertyNames(document.RootElement).Where(name => !allowed.Contains(name, StringComparer.Ordinal)))
        {
            string lower = name.ToLowerInvariant();
            Assert.DoesNotContain(forbidden, word => lower.Contains(word, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Export_OtherPeopleData_NotIncluded()
    {
        SeedCustomer();
        // Чужое: события, сессии, устройства, записи журнала и учётные данные администратора.
        _keycloak.LoginEvents.Add(new LoginEvent(
            DateTimeOffset.UtcNow, LoginEventTypes.LOGIN, TestUser.AdminInAdminMode.Id, "203.0.113.77", "sandbox-bff", null, "admin-login", "s-admin"));
        _factory.LoginDevices.Add(TestUser.AdminInAdminMode, "s-admin", "AdminBrowser/1.0 (SecretOS)");
        _keycloak.AddCredential(TestUser.AdminInAdminMode, new UserCredential("admin-cred", Credentials.PASSKEY, "ключ-админа", _created));
        await RecordAsync(Entry(AuditActions.USER_ROLE_CHANGED, TestUser.AdminInAdminMode.Id, "admin-login", TestUser.AdminInAdminMode.Id, "admin-self"));
        await RecordAsync(Entry(AuditActions.USER_RESTRICTION_CHANGED, TestUser.AdminInAdminMode.Id, "admin-login", TestUser.ManagerInManagerMode.Id, "manager"));

        string text = (await (await GetAsync(TestUser.Customer)).Content.ReadAsStringAsync());

        foreach (string foreign in new[]
        {
            "203.0.113.77", "AdminBrowser", "SecretOS", "ключ-админа", "admin-private@sandbox.test", "admin-login", TestUser.AdminInAdminMode.Phone,
            TestUser.AdminInAdminMode.Id.ToString(), TestUser.ManagerInManagerMode.Id.ToString(), "s-admin", STAFF_NAME,
        })
        {
            Assert.DoesNotContain(foreign, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Export_AlwaysOwnData_EvenIfIdentifierIsPassed()
    {
        SeedCustomer();
        _keycloak.Add(TestUser.ManagerInManagerMode, [AuthModes.MANAGER], email: "manager-private@sandbox.test");

        // Идентификатор из запроса не читается: ни в пути, ни в параметрах.
        using HttpResponseMessage viaQuery = await GetAsync(TestUser.Customer, $"{PATH}?userId={TestUser.ManagerInManagerMode.Id}");
        JsonElement file = await FileAsync(viaQuery);

        Assert.Equal(TestUser.Customer.Id, file.GetProperty("userId").GetGuid());
        Assert.DoesNotContain("manager-private@sandbox.test", file.GetRawText(), StringComparison.Ordinal);
        using HttpResponseMessage viaPath = await GetAsync(TestUser.Customer, $"{PATH}/{TestUser.ManagerInManagerMode.Id}");
        Assert.Equal(HttpStatusCode.NotFound, viaPath.StatusCode);
    }

    [Fact]
    public async Task Export_ManagerSeesOnlyOwnProfile_NotCustomers()
    {
        SeedCustomer();
        _keycloak.Add(TestUser.ManagerInManagerMode, [AuthModes.MANAGER]);

        JsonElement file = await FileAsync(await GetAsync(TestUser.ManagerInManagerMode));

        Assert.Equal(TestUser.ManagerInManagerMode.Id, file.GetProperty("userId").GetGuid());
        Assert.DoesNotContain(TestUser.Customer.Phone, file.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("customer@sandbox.test", file.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_Journal_RecordedWithoutContent_AndMetricGrows()
    {
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);
        SeedCustomer();

        using HttpResponseMessage response = await GetAsync(TestUser.Customer);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        AuditEntry entry = Assert.Single(_factory.AuditLog.Entries, found => found.Action == AuditActions.USER_DATA_EXPORTED);
        Assert.Equal(TestUser.Customer.Id, entry.ObjectId);
        Assert.Equal(TestUser.Customer.Id, entry.ActorId);
        Assert.Equal("""{"format":"json"}""", entry.Changes);
        Assert.DoesNotContain("customer@sandbox.test", entry.Changes, StringComparison.Ordinal);
        Assert.True(metrics.Sum("data_exports", ("result", "ok")) >= 1);
        Assert.All(metrics.TagValues("data_exports"), value => Assert.Contains(value, new[] { "ok", "error" }));
    }

    [Fact]
    public async Task Export_NextExport_ShowsPreviousExportInJournalSection()
    {
        await GetAsync(TestUser.Customer);

        JsonElement file = await FileAsync(await GetAsync(TestUser.Customer));

        Assert.Contains(
            file.GetProperty("auditLog").GetProperty("aboutYou").EnumerateArray(),
            item => item.GetProperty("action").GetString() == AuditActions.USER_DATA_EXPORTED && item.GetProperty("performedBy").GetString() == "self");
    }

    [Fact]
    public async Task Export_ServerUnavailable_ApiError_NoJournalEntry_ErrorMetric()
    {
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);
        _keycloak.EventsUnavailable = true;

        using HttpResponseMessage response = await GetAsync(TestUser.Customer);

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(body.RootElement.GetProperty("isError").GetBoolean());
        Assert.Equal("auth.provider.unavailable", body.RootElement.GetProperty("error").GetProperty("messages")[0].GetProperty("code").GetString());
        Assert.DoesNotContain(_factory.AuditLog.Entries, found => found.Action == AuditActions.USER_DATA_EXPORTED);
        Assert.True(metrics.Sum("data_exports", ("result", "error")) >= 1);
    }

    [Fact]
    public async Task Export_WithoutLogin_401_ApiError()
    {
        using HttpClient anonymous = _factory.CreateClient();

        using HttpResponseMessage response = await anonymous.GetAsync(new Uri(PATH, UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(body.RootElement.GetProperty("isError").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("result").ValueKind);
    }

    [Fact]
    public async Task Export_OldLogin_StillAllowed_NoReauthenticationNeeded()
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.Customer, authenticatedAt: DateTimeOffset.UtcNow.AddDays(-3), sessionId: CURRENT);

        using HttpResponseMessage response = await client.GetAsync(new Uri(PATH, UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Export_OverLimit_429_PerPerson_RetryAfter_ApiError()
    {
        using WebApplicationFactory<Program> limited = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:Enabled", "true");
            builder.UseSetting("RateLimiting:DataExport:PermitLimit", "2");
        });
        using HttpClient customer = Client(limited, TestUser.Customer);
        using HttpClient other = Client(limited, TestUser.AdminInAdminMode);

        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await customer.GetAsync(new Uri(PATH, UriKind.Relative))).StatusCode);
        }

        using HttpResponseMessage rejected = await customer.GetAsync(new Uri(PATH, UriKind.Relative));
        using HttpResponseMessage otherPerson = await other.GetAsync(new Uri(PATH, UriKind.Relative));

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.NotEmpty(rejected.Headers.GetValues("Retry-After"));
        using JsonDocument body = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync());
        Assert.Equal("auth.rate_limited", body.RootElement.GetProperty("error").GetProperty("messages")[0].GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.OK, otherPerson.StatusCode); // лимит у каждого свой
        Assert.Equal(2, _factory.AuditLog.Entries.Count(found => found.Action == AuditActions.USER_DATA_EXPORTED && found.ObjectId == TestUser.Customer.Id));
    }

    [Fact]
    public async Task Export_Limit_DefaultFiveAnHour()
    {
        using WebApplicationFactory<Program> limited = _factory.WithWebHostBuilder(builder => builder.UseSetting("RateLimiting:Enabled", "true"));
        using HttpClient client = Client(limited, TestUser.Customer);

        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri(PATH, UriKind.Relative))).StatusCode);
        }

        using HttpResponseMessage rejected = await client.GetAsync(new Uri(PATH, UriKind.Relative));

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.InRange(int.Parse(rejected.Headers.GetValues("Retry-After").Single(), System.Globalization.CultureInfo.InvariantCulture), 1, 3600);
    }

    [Fact]
    public async Task Export_Sections_MatchDescribedContents()
    {
        JsonElement file = await FileAsync(await GetAsync(TestUser.Customer));

        string[] described = [.. DataExportContents.Included.Select(item => item.Section)];
        string[] actual = [.. file.EnumerateObject().Select(property => property.Name).Except(["schemaVersion", "generatedAt", "userId", "about"])];

        Assert.Equal(described.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
        Assert.Equal(DataExportContents.Excluded.Count, file.GetProperty("about").GetProperty("excluded").GetArrayLength());
        Assert.All(DataExportContents.Excluded, item =>
        {
            Assert.False(string.IsNullOrWhiteSpace(item.Item));
            Assert.False(string.IsNullOrWhiteSpace(item.Reason));
        });
    }

    [GeneratedRegex("^[a-z][A-Za-z]*$")]
    private static partial Regex CamelCase();

    [Fact]
    public async Task Export_FieldNames_CamelCase()
    {
        SeedCustomer();

        JsonElement file = await FileAsync(await GetAsync(TestUser.Customer));

        Assert.All(PropertyNames(file).Where(name => name != "changes"), name => Assert.Matches(CamelCase(), name));
    }

    private static readonly DateTimeOffset _lastLogin = DateTimeOffset.Parse("2026-11-30T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    private void SeedCustomer()
    {
        TestUser user = TestUser.Customer;
        _keycloak.SetConsent(user, "2026-10-01", _created, "phone-code");
        _keycloak.Link(user, "yandex");
        _keycloak.AddCredential(user, new UserCredential(SECRET_CREDENTIAL_ID, Credentials.OTP, "Google Authenticator", _created));
        _keycloak.AddCredential(user, new UserCredential(SECRET_CREDENTIAL_ID + "-pk", Credentials.PASSKEY, "MacBook", _created.AddDays(1)));
        _keycloak.AddCredential(user, new UserCredential(SECRET_CREDENTIAL_ID + "-rc", Credentials.RECOVERY_CODES, null, _created, 8, 10));
        _keycloak.SetAppRoles(user, FakeIdentityAdmin.MANAGER_1C, "operator");
        _factory.LoginDevices.Add(user, CURRENT, MAC_CHROME);
        _factory.LoginDevices.Add(user, "s-phone", IPHONE_SAFARI);
        _factory.LoginDevices.Add(user, SECRET_SESSION, "OldBrowser/1.0");

        // Новые сверху, как у Keycloak. Секреты — в деталях событий: оттуда выгрузка их брать не должна.
        Dictionary<string, string> secretDetails = new(StringComparer.Ordinal) { ["code_id"] = SECRET_CODE, ["refresh_token"] = SECRET_TOKEN };
        _keycloak.LoginEvents.Add(new LoginEvent(_lastLogin, LoginEventTypes.LOGIN, user.Id, "10.0.0.1", "sandbox-bff", null, "79990000001", "s-phone", secretDetails));
        _keycloak.LoginEvents.Add(new LoginEvent(_lastLogin.AddHours(-1), LoginEventTypes.LOGIN_ERROR, user.Id, "10.0.0.2", "sandbox-bff", "invalid_user_credentials", "79990000001", null, secretDetails));
        _keycloak.LoginEvents.Add(new LoginEvent(_lastLogin.AddHours(-2), LoginEventTypes.LOGOUT, user.Id, "10.0.0.1", "sandbox-bff", null, "79990000001", SECRET_SESSION, secretDetails));
        _keycloak.LoginEvents.Add(new LoginEvent(_lastLogin.AddDays(-1), LoginEventTypes.LOGIN, user.Id, "10.0.0.1", "sandbox-bff", null, "79990000001", CURRENT, secretDetails));

        // Журнал: над ним — он сам и сотрудник (имя сотрудника не должно попасть); сделал он — над ролью.
        _factory.AuditLog.RecordAsync(Entry(AuditActions.USER_SIGN_IN_METHOD_CHANGED, user.Id, user.Phone, user.Id, user.Phone), [], CancellationToken.None).GetAwaiter().GetResult();
        _factory.AuditLog.RecordAsync(
            AuditEntry.Create(
                DateTimeOffset.UtcNow, AuditActions.USER_RESTRICTION_CHANGED, AuditActions.USER_OBJECT, user.Id, user.Phone, """{"blocked":{"old":false,"new":true}}""",
                TestUser.AdminInAdminMode.Id, STAFF_NAME + " " + TestUser.AdminInAdminMode.Phone, AuthModes.ADMIN, null),
            [],
            CancellationToken.None).GetAwaiter().GetResult();
        _factory.AuditLog.RecordAsync(
            AuditEntry.Create(DateTimeOffset.UtcNow, AuditActions.ROLE_CREATED, AuditActions.ROLE_OBJECT, Guid.NewGuid(), "secret-role-name", "{}", user.Id, user.Phone, AuthModes.ADMIN, null),
            [],
            CancellationToken.None).GetAwaiter().GetResult();
    }

    private static AuditEntry Entry(string action, Guid actor, string actorName, Guid objectId, string objectName) =>
        AuditEntry.Create(DateTimeOffset.UtcNow, action, AuditActions.USER_OBJECT, objectId, objectName, "{}", actor, actorName, AuthModes.ADMIN, null);

    private Task RecordAsync(AuditEntry entry) => _factory.AuditLog.RecordAsync(entry, [], CancellationToken.None);

    private static IEnumerable<string> PropertyNames(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    yield return property.Name;
                    foreach (string nested in PropertyNames(property.Value))
                    {
                        yield return nested;
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    foreach (string nested in PropertyNames(item))
                    {
                        yield return nested;
                    }
                }

                break;
            default:
                break;
        }
    }

    private Task<HttpResponseMessage> GetAsync(TestUser user, string path = PATH)
    {
        HttpClient client = _factory.CreateClientFor(user, sessionId: CURRENT);
        return client.GetAsync(new Uri(path, UriKind.Relative));
    }

    // Клиент производного сервера (со своими настройками лимита): токен тот же — ключи подписи общие у фабрики и её производных.
    private HttpClient Client(WebApplicationFactory<Program> server, TestUser user)
    {
        HttpClient client = server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", _factory.CreateToken(user, sessionId: CURRENT));
        return client;
    }

    private static async Task<JsonElement> FileAsync(HttpResponseMessage response)
    {
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        using JsonDocument body = JsonDocument.Parse(text);
        return body.RootElement.Clone();
    }
}
