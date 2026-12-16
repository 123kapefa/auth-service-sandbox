using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using AuthService.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using PlatformAuth;
using PlatformAuth.Revocation;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>
/// Весь сервис в памяти. Keycloak не нужен: ключи подписи подменены тестовым RSA-ключом,
/// остальная проверка токена (iss, aud, срок, RS256), политики и права — настоящие.
/// </summary>
public sealed class AuthServiceWebFactory : WebApplicationFactory<Program>
{
    // Как в appsettings.Development.json: тесты проверяют ту же конфигурацию, с которой сервис запускается.
    public const string ISSUER = "http://localhost:8180/realms/sandbox";
    public const string AUDIENCE = "sandbox-api";

    // Порт 1 никто не слушает: база гарантированно недоступна, тесты не зависят от Docker.
    private const string UNREACHABLE_DATABASE = "Host=127.0.0.1;Port=1;Database=auth_service;Username=test;Password=test;Timeout=1";

    private readonly RSA _rsa = RSA.Create(2048);
    private readonly RsaSecurityKey _signingKey;

    public AuthServiceWebFactory()
    {
        _signingKey = new RsaSecurityKey(_rsa) { KeyId = "test-key" };
        ServiceRegistry.OnRegistered = IdentityAdmin.AddServiceAccount;
    }

    /// <summary>Подставной сервер входа вместо Keycloak.</summary>
    public FakeIdentityProvider IdentityProvider { get; } = new();

    /// <summary>Вход сотрудников для проекта со StaffLogin (19.6): просьбы завести рабочий аккаунт приглашаемого.</summary>
    public FakeStaffDirectory StaffDirectory { get; } = new();

    /// <summary>Отметки об отзыве в памяти вместо Redis.</summary>
    public InMemoryTokenRevocations Revocations { get; } = new();

    /// <summary>Журнал в памяти вместо Postgres.</summary>
    public InMemoryAuditLog AuditLog { get; } = new();

    /// <summary>Подставной Admin API вместо Keycloak.</summary>
    public FakeIdentityAdmin IdentityAdmin { get; } = new();

    /// <summary>Регистрация клиентов Keycloak (ключи сервисов) в памяти.</summary>
    public FakeServiceRegistry ServiceRegistry { get; } = new();

    /// <summary>Ключи сервисов в памяти вместо Postgres.</summary>
    public InMemoryServiceKeyStore ServiceKeys { get; } = new();

    /// <summary>Подписки на события в памяти вместо Postgres (14.2).</summary>
    public InMemoryEventSubscriptions Subscriptions { get; } = new();

    /// <summary>Позиция опроса Keycloak и отпечатки событий в памяти (14.2).</summary>
    public InMemoryExternalEvents ExternalEvents { get; } = new();

    /// <summary>Отправка вебхуков в памяти: что ушло подписчикам (14.2).</summary>
    public RecordingWebhookSender Webhooks { get; } = new();
    /// <summary>Приглашения сотрудников в памяти вместо Postgres.</summary>
    public InMemoryInvitationStore Invitations { get; } = new();

    /// <summary>Запросы на удаление аккаунта в памяти вместо Postgres (15.3).</summary>
    public InMemoryAccountDeletions AccountDeletions { get; } = new();

    /// <summary>Первичная настройка (16.1.1) в памяти.</summary>
    public InMemoryFirstSetupStore FirstSetup { get; } = new();

    /// <summary>Очередь доставки в памяти вместо Postgres (15.3: обезличивание событий при удалении аккаунта).</summary>
    public InMemoryOutbox Outbox { get; } = new();

    /// <summary>Устройства сессий в памяти вместо Postgres.</summary>
    public InMemoryLoginDevices LoginDevices { get; } = new();

    /// <summary>Оформление проекта в памяти вместо плагина Keycloak.</summary>
    public FakeProjectBranding Branding { get; } = new();

    public FakeProjectApps ProjectApps { get; } = new();

    /// <summary>Внешний вход проекта в памяти вместо плагина Keycloak.</summary>
    public FakeProjectExternalLogin ExternalLogin { get; } = new();

    /// <summary>Настройки кодов проекта в памяти вместо плагина Keycloak.</summary>
    public FakeProjectCodes Codes { get; } = new();

    /// <summary>Способы входа проекта в памяти вместо плагина Keycloak.</summary>
    public FakeProjectSignIn SignIn { get; } = new();

    /// <summary>Настройки согласия на обработку данных в памяти вместо плагина Keycloak.</summary>
    public FakeProjectConsent Consent { get; } = new();

    /// <summary>Требование второго фактора для ролей с правами управления в памяти вместо плагина Keycloak.</summary>
    public FakeProjectAdminSecondFactor SecondFactor { get; } = new();
    public FakeProjectPwnedPasswords PwnedPasswords { get; } = new();

    /// <summary>Поле номера проекта (страна по умолчанию) в памяти вместо плагина Keycloak.</summary>
    public FakeProjectPhone Phone { get; } = new();

    /// <summary>Уведомления человеку в памяти вместо плагина Keycloak.</summary>
    public FakeAccountNotices Notices { get; } = new();

    /// <summary>Журнал сервиса за время работы фабрики (для проверки идентификатора трассы и отсутствия секретов).</summary>
    public CapturingLoggerProvider Logs { get; } = new();

    /// <summary>Клиент как браузер без автоматических переходов и cookie: тест видит каждый 302 и Set-Cookie.</summary>
    public HttpClient CreateBrowserClient() =>
        CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    /// <summary>Клиент с access-токеном пользователя; null — анонимный клиент. authenticatedAt — когда «вошёл» (по умолчанию — только что).</summary>
    public HttpClient CreateClientFor(TestUser? user, DateTimeOffset? authenticatedAt = null, string? sessionId = null)
    {
        HttpClient client = CreateClient();
        if (user is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken(user, authenticatedAt, sessionId));
        }

        return client;
    }

    /// <summary>Клиент с заранее выпущенным токеном (например, «старым» — до отзыва).</summary>
    public HttpClient CreateClientWithToken(string token)
    {
        HttpClient client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return client;
    }

    public string CreateToken(
        TestUser user,
        DateTimeOffset? authenticatedAt = null,
        string? sessionId = null,
        DateTimeOffset? issuedAt = null,
        string authorizedParty = "sandbox-bff",
        IReadOnlyDictionary<string, object>? extraClaims = null)
    {
        ArgumentNullException.ThrowIfNull(user);

        DateTime now = (issuedAt ?? DateTimeOffset.UtcNow).UtcDateTime;
        var claims = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [AuthClaims.SUBJECT] = user.Id.ToString(),
            [AuthClaims.PHONE] = user.Phone,
            [AuthClaims.ROLE] = user.Roles.ToArray(),
            [AuthClaims.AVAILABLE_ROLES] = user.Roles.ToArray(),
            [AuthClaims.ACTIVE_MODE] = user.ActiveMode,
            [AuthClaims.PERMISSIONS] = RealmPermissions.Of(user.ActiveMode, user.Roles),
            [AuthClaims.AUTH_TIME] = (authenticatedAt ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds(),
            [AuthClaims.SESSION_ID] = sessionId ?? $"session-{user.Id:N}",
            [AuthClaims.AUTHORIZED_PARTY] = authorizedParty,
        };
        foreach ((string name, object value) in extraClaims ?? new Dictionary<string, object>())
        {
            claims[name] = value;
        }

        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = ISSUER,
            Audience = AUDIENCE,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(15), // как access-токен Keycloak
            SigningCredentials = new SigningCredentials(_signingKey, SecurityAlgorithms.RsaSha256),
            Claims = claims,
        });
    }

    /// <summary>
    /// Токен сервиса проекта по ключу доступа — как его выпускает Keycloak с маппером плагина: без ролей пользователя,
    /// права — выданные сервису, client_id — какой сервис.
    /// </summary>
    public string CreateServiceToken(string clientId, Guid serviceAccountId, params string[] permissions)
    {
        DateTime now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = ISSUER,
            Audience = AUDIENCE,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(15),
            SigningCredentials = new SigningCredentials(_signingKey, SecurityAlgorithms.RsaSha256),
            Claims = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [AuthClaims.SUBJECT] = serviceAccountId.ToString(),
                [AuthClaims.ROLE] = Array.Empty<string>(),
                [AuthClaims.AVAILABLE_ROLES] = Array.Empty<string>(),
                [AuthClaims.PERMISSIONS] = permissions,
                [AuthClaims.AUTHORIZED_PARTY] = clientId,
                [AuthClaims.CLIENT_ID] = clientId,
            },
        });
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:AuthDb", UNREACHABLE_DATABASE);
        // Проверка отзыва без кэша: тест проверяет запрос сразу после отметки.
        builder.UseSetting("TokenRevocation:LocalCache", "00:00:00");
        // Порт метрик (Prometheus) в тестах не нужен: десятки фабрик заняли бы один и тот же порт.
        builder.UseSetting("Metrics:Port", "0");
        // Лимиты частоты в обычных тестах выключены (все запросы приходят с одного «адреса»); их проверяет RateLimitingTests.
        builder.UseSetting("RateLimiting:Enabled", "false");
        // Опрос событий Keycloak в обычных тестах выключен (база недоступна); его проверяют KeycloakEventsPollerTests, вызывая опрос напрямую.
        builder.UseSetting("Events:KeycloakPollSeconds", "0");
        // Фоновое удаление аккаунтов в обычных тестах выключено (база недоступна); его проверяют AccountDeletionTests, вызывая круг напрямую.
        builder.UseSetting("AccountDeletion:PollSeconds", "0");
        // Фоновая очистка по срокам хранения в обычных тестах выключена (иначе она бы чистила данные посреди теста); её проверяет RetentionTests, вызывая круг напрямую.
        builder.UseSetting("Retention:RunEveryMinutes", "0");
        builder.UseSetting("Retention:RunEverySeconds", "0");
        // Первичная настройка (16.1.1): сама настройка включена (с 20.11 выключенная настройка не открывается, даже если код выпущен), а фоновый выпуск кода при старте
        // мешал бы тестам и убран ниже; его проверяют отдельные тесты, а в тестах экрана код выпускает сам тест.
        builder.UseSetting("FirstSetup:Enabled", "true");
        // Ссылка «Устройства» в письме о новом устройстве строится от настроенного адреса сервиса, а не от заголовка Host запроса.
        builder.UseSetting("Notifications:PublicBaseUrl", "https://id.example.test");
        builder.ConfigureLogging(logging => logging.AddProvider(Logs));
        builder.ConfigureTestServices(services =>
        {
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                var configuration = new OpenIdConnectConfiguration { Issuer = ISSUER };
                configuration.SigningKeys.Add(_signingKey);
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
            });
            services.AddTransient<Framework.Endpoints.IEndpoint, AccessProbeEndpoints>();
            services.Remove(services.Single(d => d.ImplementationType == typeof(AuthService.Core.Features.FirstSetup.FirstSetupInitializer)));
            services.RemoveAll<IIdentityProvider>();
            services.AddSingleton<IIdentityProvider>(IdentityProvider);
            services.RemoveAll<IAuditLog>();
            services.AddSingleton<IAuditLog>(AuditLog);
            services.RemoveAll<ITokenRevocationStore>();
            services.AddSingleton<ITokenRevocationStore>(Revocations);
            services.RemoveAll<IIdentityAdmin>();
            services.AddSingleton<IIdentityAdmin>(IdentityAdmin);
            services.RemoveAll<IServiceRegistry>();
            services.AddSingleton<IServiceRegistry>(ServiceRegistry);
            services.RemoveAll<IServiceKeyStore>();
            services.AddSingleton<IServiceKeyStore>(ServiceKeys);
            services.RemoveAll<IEventSubscriptionStore>();
            services.AddSingleton<IEventSubscriptionStore>(Subscriptions);
            services.RemoveAll<IExternalEventStore>();
            services.AddSingleton<IExternalEventStore>(ExternalEvents);
            services.RemoveAll<IWebhookSender>();
            services.AddSingleton<IWebhookSender>(Webhooks);
            services.RemoveAll<IInvitationStore>();
            services.AddSingleton<IInvitationStore>(Invitations);
            services.RemoveAll<IFirstSetupStore>();
            services.AddSingleton<IFirstSetupStore>(FirstSetup);
            services.RemoveAll<IAccountDeletionStore>();
            services.AddSingleton<IAccountDeletionStore>(AccountDeletions);
            services.RemoveAll<IOutboxStore>();
            services.AddSingleton<IOutboxStore>(Outbox);
            services.RemoveAll<ILoginDeviceStore>();
            services.AddSingleton<ILoginDeviceStore>(LoginDevices);
            services.RemoveAll<IStaffDirectory>();
            services.AddSingleton<IStaffDirectory>(StaffDirectory);
            services.RemoveAll<IProjectBranding>();
            services.AddSingleton<IProjectBranding>(Branding);
            services.RemoveAll<IProjectApps>();
            services.AddSingleton<IProjectApps>(ProjectApps);
            services.RemoveAll<IProjectExternalLogin>();
            services.AddSingleton<IProjectExternalLogin>(ExternalLogin);
            services.RemoveAll<IProjectCodes>();
            services.AddSingleton<IProjectCodes>(Codes);
            services.RemoveAll<IProjectSignIn>();
            services.AddSingleton<IProjectSignIn>(SignIn);
            services.RemoveAll<IProjectConsent>();
            services.AddSingleton<IProjectConsent>(Consent);
            services.RemoveAll<IProjectAdminSecondFactor>();
            services.AddSingleton<IProjectAdminSecondFactor>(SecondFactor);
            services.RemoveAll<IProjectPwnedPasswords>();
            services.AddSingleton<IProjectPwnedPasswords>(PwnedPasswords);
            services.RemoveAll<IProjectPhone>();
            services.AddSingleton<IProjectPhone>(Phone);
            services.RemoveAll<IAccountNotices>();
            services.AddSingleton<IAccountNotices>(Notices);
            // Ключи шифрования — в памяти: база в тестах недоступна.
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _rsa.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>Тестовый пользователь — как пользователи realm sandbox.</summary>
public sealed record TestUser(string Name, Guid Id, string Phone, IReadOnlyList<string> Roles, string ActiveMode)
{
    public static TestUser Customer { get; } =
        new("покупатель", Guid.NewGuid(), "+79990000001", [AuthModes.CUSTOMER], AuthModes.CUSTOMER);

    public static TestUser AdminInCustomerMode { get; } =
        new("админ в режиме customer", Guid.NewGuid(), "+79990000002", [AuthModes.CUSTOMER, AuthModes.ADMIN], AuthModes.CUSTOMER);

    public static TestUser ManagerInCustomerMode { get; } =
        new("менеджер в режиме customer", Guid.NewGuid(), "+79990000003", [AuthModes.CUSTOMER, AuthModes.MANAGER], AuthModes.CUSTOMER);

    public static TestUser AdminInAdminMode { get; } =
        new("админ в режиме admin", Guid.NewGuid(), "+71234567890", [AuthModes.CUSTOMER, AuthModes.ADMIN], AuthModes.ADMIN);

    public static TestUser ManagerInManagerMode { get; } =
        new("менеджер в режиме manager", Guid.NewGuid(), "+70987654321", [AuthModes.CUSTOMER, AuthModes.MANAGER], AuthModes.MANAGER);

    public override string ToString() => Name;
}
