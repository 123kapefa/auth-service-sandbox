using System.Net;
using System.Text;
using AuthService.Core.Abstractions;
using AuthService.Infrastructure.Keycloak;
using CSharpFunctionalExtensions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using PlatformAuth;
using SharedKernel;
using Xunit;

namespace AuthService.UnitTests;

// Admin API Keycloak подменён HTTP-заглушкой: что клиент отправляет и как разбирает ответы.
public sealed class KeycloakAdminClientTests : IDisposable
{
    private const string INTERNAL = "http://keycloak:8180/realms/sandbox/protocol/openid-connect";
    private const string ADMIN = "http://keycloak:8180/admin/realms/sandbox";
    private static readonly Guid _userId = Guid.Parse("a2b3805f-2d09-4c35-ab2e-adc8ae75b01c");

    private readonly FakeKeycloak _keycloak = new();

    [Fact]
    public async Task GetClients_DisabledClientsAreNotApps_ClosedAccountConsoleAmongThem()
    {
        // Кабинет Keycloak закрыт (клиенты выключены): среди приложений человека и админа его быть не должно.
        IReadOnlyList<ClientInfo> clients = (await CreateClient().GetClientsAsync(default)).Value;

        Assert.Equal(["manager-1c", "no-flag", "sandbox-bff"], [.. clients.Select(client => client.ClientId)]);
    }

    [Fact]
    public async Task GetAppAccess_DisabledClientsAreNotListed()
    {
        IReadOnlyList<AppAccessInfo> apps = (await CreateClient().GetAppAccessAsync(_userId, default)).Value;

        Assert.Equal(["manager-1c", "no-flag", "sandbox-bff"], [.. apps.Select(app => app.ClientId)]);
    }

    [Fact]
    public async Task GetUser_UsesServiceAccountToken_AndInternalAdminApiNextToTokenEndpoint()
    {
        IdentityUser user = (await CreateClient().GetUserAsync(_userId, default)).Value;

        FakeKeycloak.Request token = Assert.Single(_keycloak.TokenRequests);
        Assert.Equal($"{INTERNAL}/token", token.Url);
        Assert.Equal("client_credentials", token.Form["grant_type"]);
        Assert.Equal("sandbox-bff", token.Form["client_id"]);
        Assert.Equal("test-secret", token.Form["client_secret"]);

        (string url, string? bearer) = Assert.Single(_keycloak.AdminRequests);
        Assert.Equal($"{ADMIN}/users/{_userId}", url);
        Assert.Equal("service-token", bearer);

        Assert.Equal(_userId, user.Id);
        Assert.Equal("79990000001", user.Username);
        Assert.Equal("customer@sandbox.test", user.Email);
        Assert.Equal("+79990000001", user.Phone);
        Assert.Equal("customer", user.ActiveMode);
        Assert.True(user.Enabled);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1790000000000), user.CreatedAt);
        Assert.Equal("password,email-code", user.DisabledSignInMethods);
        Assert.Equal(new DateTimeOffset(2026, 10, 6, 9, 30, 0, 123, TimeSpan.Zero).AddTicks(4560), user.PhoneChangedAt);
        Assert.Equal("+79990000009", user.PreviousPhone);
    }

    [Fact]
    public async Task LinkedProviders_FromFederatedIdentities()
    {
        IReadOnlyList<string> providers = (await CreateClient().GetLinkedProvidersAsync(_userId, default)).Value;

        Assert.Equal($"{ADMIN}/users/{_userId}/federated-identity", _keycloak.AdminRequests.Single().Url);
        Assert.Equal(["esia", "yandex"], providers);
    }

    [Fact]
    public async Task UnlinkProvider_DeletesFederatedIdentity()
    {
        Assert.True((await CreateClient().UnlinkProviderAsync(_userId, "yandex", default)).IsSuccess);

        Assert.Equal($"{ADMIN}/users/{_userId}/federated-identity/yandex", _keycloak.AdminRequests.Single().Url);
    }

    [Fact]
    public async Task FindUsersByPhone_LoginAndPhoneAttribute_Merged()
    {
        IReadOnlyList<IdentityUser> owners = (await CreateClient().FindUsersByPhoneAsync("79990000001", default)).Value;

        Assert.Equal(
            [$"{ADMIN}/users?username=79990000001&exact=true&briefRepresentation=false", $"{ADMIN}/users?q=phone%3A%2B79990000001&briefRepresentation=false"],
            _keycloak.AdminRequests.Select(request => request.Url));
        Assert.Equal(_userId, Assert.Single(owners).Id); // тот же пользователь по логину и по атрибуту — один раз
    }

    [Fact]
    public async Task UpdateUser_ChangesUsernameAndAttributes_KeepsTheRest()
    {
        UnitResult<Error> result = await CreateClient().UpdateUserAsync(
            _userId,
            new UserChanges(null, new Dictionary<string, string?> { ["phone"] = "+79990000042", ["phone_previous"] = null }, "79990000042"),
            default);

        Assert.True(result.IsSuccess);
        using System.Text.Json.JsonDocument sent = System.Text.Json.JsonDocument.Parse(Assert.Single(_keycloak.Bodies));
        Assert.Equal("79990000042", sent.RootElement.GetProperty("username").GetString());
        Assert.Equal("customer@sandbox.test", sent.RootElement.GetProperty("email").GetString());
        System.Text.Json.JsonElement attributes = sent.RootElement.GetProperty("attributes");
        Assert.Equal("+79990000042", attributes.GetProperty("phone")[0].GetString());
        Assert.False(attributes.TryGetProperty("phone_previous", out _));
        Assert.Equal("customer", attributes.GetProperty("active_mode")[0].GetString());
    }

    [Fact]
    public async Task GetUser_OwnerMark_OnlyTheExactValueProtects()
    {
        Assert.False((await CreateClient().GetUserAsync(_userId, default)).Value.OwnerProtected); // у обычного человека метки нет

        _keycloak.OwnerMark = true;
        Assert.True((await CreateClient().GetUserAsync(_userId, default)).Value.OwnerProtected);
    }

    [Fact]
    public async Task CreateUser_PostsLoginEmailAndAttributes_ReturnsIdFromLocation()
    {
        Result<Guid, Error> result = await CreateClient().CreateUserAsync(
            new NewUser("owner@example.com", "owner@example.com", true, new Dictionary<string, string> { ["active_mode"] = "admin", ["platform.owner"] = "protected" }),
            default);

        Assert.Equal(Guid.Parse(_keycloak.CreatedId), result.Value);
        (string url, string? bearer) = Assert.Single(_keycloak.AdminRequests);
        Assert.Equal($"{ADMIN}/users", url);
        Assert.Equal("service-token", bearer);
        using System.Text.Json.JsonDocument sent = System.Text.Json.JsonDocument.Parse(Assert.Single(_keycloak.Bodies));
        Assert.Equal("owner@example.com", sent.RootElement.GetProperty("username").GetString());
        Assert.Equal("owner@example.com", sent.RootElement.GetProperty("email").GetString());
        Assert.True(sent.RootElement.GetProperty("enabled").GetBoolean());
        Assert.True(sent.RootElement.GetProperty("emailVerified").GetBoolean());
        Assert.Equal("admin", sent.RootElement.GetProperty("attributes").GetProperty("active_mode")[0].GetString());
        Assert.Equal("protected", sent.RootElement.GetProperty("attributes").GetProperty("platform.owner")[0].GetString());
        Assert.False(sent.RootElement.TryGetProperty("credentials", out _)); // пароль — отдельным запросом
    }

    [Fact]
    public async Task CreateUser_Conflict409_IsUserExists_AndServerError_IsUnavailable()
    {
        NewUser user = new("owner@example.com", null, false, new Dictionary<string, string>());

        _keycloak.PostStatus = HttpStatusCode.Conflict;
        Error exists = (await CreateClient().CreateUserAsync(user, default)).Error;
        _keycloak.PostStatus = HttpStatusCode.InternalServerError;
        Error down = (await CreateClient().CreateUserAsync(user, default)).Error;

        Assert.Equal(("users.exists", ErrorType.CONFLICT), (exists.Messages[0].Code, exists.Type));
        Assert.Equal("auth.provider.unavailable", down.Messages[0].Code);
    }

    [Fact]
    public async Task SetPassword_PutsPermanentPassword_ToResetPassword()
    {
        UnitResult<Error> result = await CreateClient().SetPasswordAsync(_userId, "Correct-Horse-Battery-9", default);

        Assert.True(result.IsSuccess);
        Assert.Equal($"{ADMIN}/users/{_userId}/reset-password", Assert.Single(_keycloak.AdminRequests).Url);
        using System.Text.Json.JsonDocument sent = System.Text.Json.JsonDocument.Parse(Assert.Single(_keycloak.Bodies));
        Assert.Equal("password", sent.RootElement.GetProperty("type").GetString());
        Assert.Equal("Correct-Horse-Battery-9", sent.RootElement.GetProperty("value").GetString());
        Assert.False(sent.RootElement.GetProperty("temporary").GetBoolean()); // человека не просят сменить пароль при входе
    }

    [Fact]
    public async Task SetPassword_400_IsPasswordRejected_AndServerError_IsUnavailable()
    {
        _keycloak.PutStatus = HttpStatusCode.BadRequest;
        Error rejected = (await CreateClient().SetPasswordAsync(_userId, "x", default)).Error;
        _keycloak.PutStatus = HttpStatusCode.InternalServerError;
        Error down = (await CreateClient().SetPasswordAsync(_userId, "x", default)).Error;

        Assert.Equal(("users.password_rejected", ErrorType.VALIDATION), (rejected.Messages[0].Code, rejected.Type));
        Assert.Equal("auth.provider.unavailable", down.Messages[0].Code);
    }

    [Fact]
    public async Task UpdateUser_Conflict409OnUsername_IsPhoneTaken_NotProviderFailure()
    {
        _keycloak.PutStatus = HttpStatusCode.Conflict;

        UnitResult<Error> result = await CreateClient().UpdateUserAsync(
            _userId, new UserChanges(null, new Dictionary<string, string?> { ["phone"] = "+79990000042" }, "79990000042"), default);

        Assert.Equal("users.phone_taken", result.Error.Messages[0].Code);
        Assert.Equal(ErrorType.CONFLICT, result.Error.Type);
    }

    [Fact]
    public async Task UpdateUser_Conflict409WithoutUsername_StaysProviderFailure()
    {
        _keycloak.PutStatus = HttpStatusCode.Conflict;

        UnitResult<Error> result = await CreateClient().UpdateUserAsync(_userId, new UserChanges(false, new Dictionary<string, string?>()), default);

        Assert.Equal(ErrorType.FAILURE, result.Error.Type);
    }

    [Fact]
    public async Task UpdateUser_NoUsername_LoginNotSent()
    {
        await CreateClient().UpdateUserAsync(_userId, new UserChanges(false, new Dictionary<string, string?>()), default);

        using System.Text.Json.JsonDocument sent = System.Text.Json.JsonDocument.Parse(Assert.Single(_keycloak.Bodies));
        Assert.Equal("79990000001", sent.RootElement.GetProperty("username").GetString()); // как прочитали
        Assert.False(sent.RootElement.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task ServiceAccountToken_IsReusedUntilExpiry()
    {
        IIdentityAdmin client = CreateClient();

        await client.GetUserAsync(_userId, default);
        await client.GetUserAsync(_userId, default);

        Assert.Single(_keycloak.TokenRequests);
        Assert.Equal(2, _keycloak.AdminRequests.Count);
    }

    [Fact]
    public async Task UnknownUser_IsNotFound()
    {
        _keycloak.UserStatus = HttpStatusCode.NotFound;

        Error error = (await CreateClient().GetUserAsync(_userId, default)).Error;

        Assert.Equal(ErrorType.NOT_FOUND, error.Type);
        Assert.Equal("users.not_found", error.Messages[0].Code);
    }

    [Fact]
    public async Task RejectedServiceAccount_IsUnavailable()
    {
        _keycloak.TokenStatus = HttpStatusCode.Unauthorized;

        Result<IdentityUser, Error> result = await CreateClient().GetUserAsync(_userId, default);

        Assert.Equal("auth.provider.unavailable", result.Error.Messages[0].Code);
        Assert.Empty(_keycloak.AdminRequests);
    }

    [Fact]
    public async Task Credentials_NoSecrets_LabelsDates_RecoveryCodeCounters()
    {
        IReadOnlyList<UserCredential> credentials = (await CreateClient().GetCredentialsAsync(_userId, default)).Value;

        Assert.Equal($"{ADMIN}/users/{_userId}/credentials", _keycloak.AdminRequests.Single().Url);
        Assert.Equal(["c-password", "c-otp", "c-codes", "c-broken"], credentials.Select(credential => credential.Id));
        UserCredential otp = credentials[1];
        Assert.Equal(("otp", "Телефон"), (otp.Type, otp.Label));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1790000100000), otp.CreatedAt);
        Assert.Equal((9, 12), (credentials[2].Remaining, credentials[2].Total));
        Assert.Equal((null, null), (credentials[3].Remaining, credentials[3].Total));

        // Секрет, даже если он пришёл в ответе, в модель не попадает.
        Assert.DoesNotContain("TOP-SECRET-VALUE", System.Text.Json.JsonSerializer.Serialize(credentials), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoginEvents_OfUser_WithSession()
    {
        IReadOnlyList<LoginEvent> events = (await CreateClient().GetLoginEventsAsync(
            _userId, [LoginEventTypes.LOGIN, LoginEventTypes.LOGIN_ERROR], 0, 50, default)).Value;

        Assert.Equal(
            $"{ADMIN}/events?type=LOGIN&type=LOGIN_ERROR&first=0&max=50&user={_userId}",
            _keycloak.AdminRequests.Single().Url);
        Assert.Equal(("LOGIN", "s-1", null), (events[0].Type, events[0].SessionId, events[0].Error));
        Assert.Equal(("LOGIN_ERROR", null, "invalid_user_credentials"), (events[1].Type, events[1].SessionId, events[1].Error));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1790000400000), events[0].Time);
        Assert.Equal("79990000001", events[1].Username);
    }

    [Fact]
    public async Task LoginEventsSettings_ReadFromEventsConfig_WithViewEventsRoleEndpoint()
    {
        LoginEventsSettings settings = (await CreateClient().GetLoginEventsSettingsAsync(default)).Value;

        Assert.Equal($"{ADMIN}/events/config", _keycloak.AdminRequests.Single().Url);
        Assert.Equal(new LoginEventsSettings(true, 2592000), settings);
    }

    public void Dispose() => _keycloak.Dispose();

    private IIdentityAdmin CreateClient()
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Authentication:Authority"] = "http://localhost:8180/realms/sandbox",
            ["Authentication:MetadataAddress"] = "http://keycloak:8180/realms/sandbox/.well-known/openid-configuration",
            ["Authentication:Audience"] = "sandbox-api",
            ["Authentication:RequireHttpsMetadata"] = "false",
            ["Keycloak:ClientId"] = "sandbox-bff",
            ["Keycloak:ClientSecret"] = "test-secret",
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions<JwtAuthenticationOptions>().Bind(configuration.GetSection(JwtAuthenticationOptions.SECTION_NAME));
        services.AddInfrastructureKeycloak(configuration);
        services.ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(() => _keycloak));
        return services.BuildServiceProvider().GetRequiredService<IIdentityAdmin>();
    }

    /// <summary>Discovery (token — внутренний), token по client_credentials и GET пользователя в Admin API.</summary>
    private sealed class FakeKeycloak : HttpMessageHandler
    {
        private const string DISCOVERY = $$"""
            {
              "issuer": "http://localhost:8180/realms/sandbox",
              "authorization_endpoint": "http://localhost:8180/realms/sandbox/protocol/openid-connect/auth",
              "token_endpoint": "{{INTERNAL}}/token",
              "jwks_uri": "{{INTERNAL}}/certs"
            }
            """;

        private const string USER = """
            {
              "id": "a2b3805f-2d09-4c35-ab2e-adc8ae75b01c",
              "username": "79990000001",
              "email": "customer@sandbox.test",
              "enabled": true,
              "createdTimestamp": 1790000000000,
              "attributes": { "phone": ["+79990000001"], "active_mode": ["customer"], "disabled_sign_in_methods": ["password,email-code"],
                              "phone_changed_at": ["2026-10-06T09:30:00.123456Z"], "phone_previous": ["+79990000009"] }
            }
            """;

        // Клиенты как отдаёт Admin API: кабинет Keycloak выключен, у одного клиента поля enabled нет (считается включённым).
        private const string CLIENTS = """
        [
          { "id": "1", "clientId": "sandbox-bff", "name": "Sandbox", "enabled": true },
          { "id": "2", "clientId": "account", "name": "${client_account}", "enabled": false },
          { "id": "3", "clientId": "account-console", "name": "${client_account-console}", "enabled": false },
          { "id": "4", "clientId": "manager-1c", "name": "Менеджер 1С", "enabled": true },
          { "id": "5", "clientId": "no-flag", "name": "Без поля enabled" }
        ]
        """;

    // Как отдаёт Admin API: секретов нет, у кодов восстановления в credentialData — счётчики.
    private const string CREDENTIALS = """
            [
              { "id": "c-password", "type": "password", "createdDate": 1790000000000, "credentialData": "{\"algorithm\":\"argon2\"}" },
              { "id": "c-otp", "type": "otp", "userLabel": "Телефон", "createdDate": 1790000100000, "credentialData": "{\"subType\":\"totp\"}" },
              { "id": "c-codes", "type": "recovery-authn-codes", "createdDate": 1790000200000, "credentialData": "{\"algorithm\":\"SHA-512\",\"totalCodes\":12,\"remainingCodes\":9}", "secretData": "{\"value\":\"TOP-SECRET-VALUE\"}" },
              { "id": "c-broken", "type": "webauthn-passwordless", "createdDate": 1790000300000, "credentialData": "not json" }
            ]
            """;

        // События входа: у LOGIN — Id начатой сессии, у ошибки — причина.
        private const string EVENTS = """
            [
              { "time": 1790000400000, "type": "LOGIN", "userId": "a2b3805f-2d09-4c35-ab2e-adc8ae75b01c", "sessionId": "s-1", "ipAddress": "10.0.0.1", "clientId": "sandbox-bff", "details": { "username": "79990000001" } },
              { "time": 1790000300000, "type": "LOGIN_ERROR", "userId": "a2b3805f-2d09-4c35-ab2e-adc8ae75b01c", "ipAddress": "10.0.0.2", "clientId": "sandbox-bff", "error": "invalid_user_credentials", "details": { "username": "79990000001" } }
            ]
            """;

        public List<Request> TokenRequests { get; } = [];

        public List<(string Url, string? Bearer)> AdminRequests { get; } = [];

        public List<string> Bodies { get; } = [];

        public HttpStatusCode TokenStatus { get; set; } = HttpStatusCode.OK;

        public HttpStatusCode UserStatus { get; set; } = HttpStatusCode.OK;

        public HttpStatusCode PutStatus { get; set; } = HttpStatusCode.NoContent;

        public HttpStatusCode PostStatus { get; set; } = HttpStatusCode.Created;

        /// <summary>В карточке пользователя есть метка защищённого владельца (атрибут platform.owner = protected).</summary>
        public bool OwnerMark { get; set; }

        public string CreatedId { get; set; } = "f6d0c3a2-1b2c-4d5e-8f90-a1b2c3d4e5f6";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.ToString();
            if (url.Contains("/admin/realms/", StringComparison.Ordinal))
            {
                AdminRequests.Add((url, request.Headers.Authorization?.Parameter));
                if (request.Method == HttpMethod.Put)
                {
                    Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                    return new HttpResponseMessage(PutStatus);
                }

                if (request.Method == HttpMethod.Post && url.EndsWith("/users", StringComparison.Ordinal))
                {
                    Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                    HttpResponseMessage created = new(PostStatus);
                    if (PostStatus == HttpStatusCode.Created)
                    {
                        created.Headers.Location = new Uri($"{ADMIN}/users/{CreatedId}");
                    }

                    return created;
                }

                if (url.Contains("/users?", StringComparison.Ordinal))
                {
                    return Json(HttpStatusCode.OK, $"[{USER}]");
                }

                if (url.EndsWith("/credentials", StringComparison.Ordinal))
                {
                    return Json(HttpStatusCode.OK, CREDENTIALS);
                }

                if (url.EndsWith("/federated-identity", StringComparison.Ordinal))
                {
                    return Json(HttpStatusCode.OK, """[{ "identityProvider": "yandex", "userId": "y-1", "userName": "a" }, { "identityProvider": "esia", "userId": "e-1" }]""");
                }

                if (url.EndsWith("/clients", StringComparison.Ordinal))
                {
                    return Json(HttpStatusCode.OK, CLIENTS);
                }

                if (url.Contains("/role-mappings/clients/", StringComparison.Ordinal))
                {
                    // Ни одна роль не выдана; закрыть доступ можно у каждого клиента (есть роль access-denied).
                    return Json(HttpStatusCode.OK, url.EndsWith("/available", StringComparison.Ordinal) ? """[{ "id": "r1", "name": "access-denied" }]""" : "[]");
                }

                if (url.EndsWith("/events/config", StringComparison.Ordinal))
                {
                    return Json(HttpStatusCode.OK, """{ "eventsEnabled": true, "eventsExpiration": 2592000, "enabledEventTypes": ["LOGIN"], "adminEventsEnabled": true }""");
                }

                if (url.Contains("/events?", StringComparison.Ordinal))
                {
                    return Json(HttpStatusCode.OK, EVENTS);
                }

                return Json(UserStatus, UserStatus == HttpStatusCode.OK ? (OwnerMark ? USER.Replace("\"attributes\": {", "\"attributes\": { \"platform.owner\": [\"protected\"],", StringComparison.Ordinal) : USER) : """{"error":"User not found"}""");
            }

            if (request.Method == HttpMethod.Get)
            {
                return Json(HttpStatusCode.OK, url.EndsWith("/certs", StringComparison.Ordinal) ? """{"keys":[]}""" : DISCOVERY);
            }

            string body = await request.Content!.ReadAsStringAsync(cancellationToken);
            TokenRequests.Add(new Request(url, QueryHelpers.ParseQuery(body)));
            return Json(TokenStatus, TokenStatus == HttpStatusCode.OK
                ? """{"access_token":"service-token","expires_in":300,"token_type":"Bearer"}"""
                : """{"error":"unauthorized_client"}""");
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
            new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        public sealed record Request(string Url, Dictionary<string, StringValues> Form);
    }
}
