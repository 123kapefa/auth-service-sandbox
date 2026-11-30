using System.Net;
using System.Text;
using AuthService.Core.Abstractions;
using AuthService.Infrastructure.Keycloak;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PlatformAuth;
using Xunit;

namespace AuthService.UnitTests;

/// <summary>
/// 13.7: каталог приложения (UUID клиента, роли и права, состав роли) кэшируется на короткий срок. Считаем обращения к Admin API Keycloak: повторное чтение — из кэша,
/// запись роли и состава сбрасывает кэш сразу (и по сообщению другой реплики), срок истекает, ошибки не запоминаются, пользователь не кэшируется никогда.
/// </summary>
public sealed class KeycloakCatalogCacheTests : IDisposable
{
    private const string APP = "sandbox-api";

    private readonly FakeKeycloak _keycloak = new();
    private readonly ManualTime _time = new(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
    private readonly InProcessCatalogChanges _changes = new();

    [Fact]
    public async Task RepeatedReads_AreServedFromCache()
    {
        IIdentityAdmin admin = CreateAdmin();

        await admin.GetAppRolesAsync(APP, default);
        int first = _keycloak.AdminRequests.Count;
        await admin.GetAppRolesAsync(APP, default);
        await admin.GetRoleCompositesAsync(APP, "customer", default);
        int afterComposites = _keycloak.AdminRequests.Count;
        await admin.GetRoleCompositesAsync(APP, "customer", default);

        Assert.Equal(2, first); // найти клиент по client_id + список ролей
        Assert.Equal(first + 1, afterComposites); // UUID клиента уже в кэше: только состав роли
        Assert.Equal(afterComposites, _keycloak.AdminRequests.Count);
    }

    [Fact]
    public async Task ClientLookup_IsSharedBetweenOperations()
    {
        IIdentityAdmin admin = CreateAdmin();

        await admin.GetAppRolesAsync(APP, default);
        await admin.GetRoleCompositesAsync(APP, "customer", default);
        await admin.GetRoleCompositesAsync(APP, "manager", default);

        Assert.Equal(1, _keycloak.AdminRequests.Count(url => url.Contains("/clients?", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Entries_ExpireAfterLifetime()
    {
        IIdentityAdmin admin = CreateAdmin(seconds: 30);
        await admin.GetAppRolesAsync(APP, default);
        int before = _keycloak.AdminRequests.Count;

        _time.Advance(TimeSpan.FromSeconds(29));
        await admin.GetAppRolesAsync(APP, default);
        Assert.Equal(before, _keycloak.AdminRequests.Count);

        _time.Advance(TimeSpan.FromSeconds(2));
        await admin.GetAppRolesAsync(APP, default);
        Assert.True(_keycloak.AdminRequests.Count > before);
    }

    [Fact]
    public async Task ZeroLifetime_DisablesCache()
    {
        IIdentityAdmin admin = CreateAdmin(seconds: 0);

        await admin.GetAppRolesAsync(APP, default);
        int first = _keycloak.AdminRequests.Count;
        await admin.GetAppRolesAsync(APP, default);

        Assert.Equal(first * 2, _keycloak.AdminRequests.Count);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("delete")]
    [InlineData("composites")]
    public async Task ChangingCatalog_ResetsCacheImmediately(string change)
    {
        IIdentityAdmin admin = CreateAdmin();
        IReadOnlyList<AppRole> before = (await admin.GetAppRolesAsync(APP, default)).Value;
        await admin.GetRoleCompositesAsync(APP, "customer", default);
        _keycloak.Roles = """[{ "id": "r1", "name": "customer", "attributes": { "kind": ["role"] } }, { "id": "r9", "name": "extra", "attributes": { "kind": ["role"] } }]""";

        var role = new AppRole(null, "extra", null, "role", null, false);
        _ = change switch
        {
            "create" => await admin.CreateAppRoleAsync(APP, role, default),
            "update" => await admin.UpdateAppRoleAsync(APP, role, default),
            "delete" => await admin.DeleteAppRoleAsync(APP, "extra", default),
            _ => await admin.SetRoleCompositesAsync(APP, "customer", ["extra"], [], default),
        };

        IReadOnlyList<AppRole> after = (await admin.GetAppRolesAsync(APP, default)).Value;
        Assert.Single(before);
        Assert.Equal(2, after.Count); // не из кэша: каталог увидел запись
        Assert.Equal(2, _keycloak.AdminRequests.Count(url => url.EndsWith("/composites/clients/c-uuid", StringComparison.Ordinal)) + 1);
    }

    [Fact]
    public async Task ChangeAnnouncedByAnotherReplica_ResetsCache()
    {
        IIdentityAdmin admin = CreateAdmin();
        Assert.Single((await admin.GetAppRolesAsync(APP, default)).Value);
        _keycloak.Roles = """[{ "id": "r1", "name": "customer", "attributes": { "kind": ["role"] } }, { "id": "r2", "name": "manager", "attributes": { "kind": ["role"] } }]""";

        Assert.Single((await admin.GetAppRolesAsync(APP, default)).Value); // пока никто не сообщил — прежнее
        _changes.Publish(APP); // другая реплика изменила каталог

        Assert.Equal(2, (await admin.GetAppRolesAsync(APP, default)).Value.Count);
    }

    [Fact]
    public async Task FreshReads_BypassCache_ForDecisionsThatWrite()
    {
        IIdentityAdmin admin = CreateAdmin();
        Assert.Single((await admin.GetAppRolesAsync(APP, default)).Value);
        await admin.GetRoleCompositesAsync(APP, "customer", default);
        _keycloak.Roles = """[{ "id": "r1", "name": "customer", "attributes": { "kind": ["role"] } }, { "id": "r2", "name": "manager", "attributes": { "kind": ["role"] } }]""";
        int before = _keycloak.AdminRequests.Count;

        // Обычное чтение — из кэша (старое); решение о правах читает мимо кэша и видит изменение, даже если сообщение другой реплики не дошло.
        Assert.Single((await admin.GetAppRolesAsync(APP, default)).Value);
        Assert.Equal(before, _keycloak.AdminRequests.Count);
        Assert.Equal(2, (await admin.GetAppRolesFreshAsync(APP, default)).Value.Count);
        await admin.GetRoleCompositesFreshAsync(APP, "customer", default);
        Assert.True(_keycloak.AdminRequests.Count >= before + 3); // клиент + роли + состав: ничего не взято из кэша
    }

    [Fact]
    public async Task ManyForeignMessages_DoNotBreakCache()
    {
        IIdentityAdmin admin = CreateAdmin();
        await admin.GetAppRolesAsync(APP, default);

        // Любой с доступом к каналу может прислать сколько угодно разных строк: таблица поколений фиксированного размера не растёт и не ломает кэш.
        for (int i = 0; i < 20_000; i++)
        {
            _changes.Publish($"junk-{i}");
        }

        Assert.Single((await admin.GetAppRolesAsync(APP, default)).Value);
    }

    [Fact]
    public async Task OtherApp_IsNotReset()
    {
        IIdentityAdmin admin = CreateAdmin();
        await admin.GetAppRolesAsync(APP, default);
        int before = _keycloak.AdminRequests.Count;

        _changes.Publish("other-app");
        await admin.GetAppRolesAsync(APP, default);

        Assert.Equal(before, _keycloak.AdminRequests.Count);
    }

    [Fact]
    public async Task Failure_IsNotCached_NewAppAppearsImmediately()
    {
        IIdentityAdmin admin = CreateAdmin();
        _keycloak.ClientExists = false;
        Assert.True((await admin.GetAppRolesAsync(APP, default)).IsFailure);

        _keycloak.ClientExists = true;

        Assert.True((await admin.GetAppRolesAsync(APP, default)).IsSuccess);
    }

    [Fact]
    public async Task User_IsNeverCached()
    {
        IIdentityAdmin admin = CreateAdmin();
        Guid id = Guid.Parse("a2b3805f-2d09-4c35-ab2e-adc8ae75b01c");

        await admin.GetUserAsync(id, default);
        await admin.GetUserAsync(id, default);

        Assert.Equal(2, _keycloak.AdminRequests.Count(url => url.EndsWith($"/users/{id}", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ReadStartedBeforeChange_DoesNotLeaveStaleEntry()
    {
        IIdentityAdmin admin = CreateAdmin();
        // Чтение списка ролей зависло в Keycloak; пока оно ждёт, каталог изменён и кэш сброшен.
        var gate = new TaskCompletionSource();
        _keycloak.RolesGate = gate.Task;
        Task<CSharpFunctionalExtensions.Result<IReadOnlyList<AppRole>, SharedKernel.Error>> slow = admin.GetAppRolesAsync(APP, default);
        await Task.Delay(50);
        _changes.Publish(APP);
        _keycloak.Roles = """[{ "id": "r1", "name": "customer", "attributes": { "kind": ["role"] } }, { "id": "r2", "name": "manager", "attributes": { "kind": ["role"] } }]""";
        gate.SetResult();
        await slow; // отдаёт то, что прочитал, но в кэш не кладёт
        _keycloak.RolesGate = null;

        Assert.Equal(2, (await admin.GetAppRolesAsync(APP, default)).Value.Count);
    }

    public void Dispose() => _keycloak.Dispose();

    private IIdentityAdmin CreateAdmin(int seconds = 30)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Authentication:Authority"] = "http://localhost:8180/realms/sandbox",
            ["Authentication:MetadataAddress"] = "http://keycloak:8180/realms/sandbox/.well-known/openid-configuration",
            ["Authentication:Audience"] = "sandbox-api",
            ["Authentication:RequireHttpsMetadata"] = "false",
            ["Keycloak:ClientId"] = "sandbox-bff",
            ["Keycloak:ClientSecret"] = "test-secret",
            ["Keycloak:CatalogCacheSeconds"] = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions<JwtAuthenticationOptions>().Bind(configuration.GetSection(JwtAuthenticationOptions.SECTION_NAME));
        services.AddSingleton<ICatalogChanges>(_changes);
        services.AddInfrastructureKeycloak(configuration);
        // После AddInfrastructureKeycloak: он регистрирует системное время, последняя регистрация главнее.
        services.AddSingleton<TimeProvider>(_time);
        services.ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(() => _keycloak));
        return services.BuildServiceProvider().GetRequiredService<IIdentityAdmin>();
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan span) => _now += span;
    }

    /// <summary>Admin API: клиент по client_id, роли клиента, состав роли, пользователь; каждое обращение к /admin/ записывается.</summary>
    private sealed class FakeKeycloak : HttpMessageHandler
    {
        public List<string> AdminRequests { get; } = [];

        public string Roles { get; set; } = """[{ "id": "r1", "name": "customer", "attributes": { "kind": ["role"] } }]""";

        public bool ClientExists { get; set; } = true;

        public Task? RolesGate { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.ToString();
            if (url.Contains("/admin/realms/", StringComparison.Ordinal))
            {
                AdminRequests.Add(url);
                if (url.Contains("/clients?", StringComparison.Ordinal))
                {
                    return Json(HttpStatusCode.OK, ClientExists ? """[{ "id": "c-uuid", "clientId": "sandbox-api", "enabled": true }]""" : "[]");
                }

                if (url.Contains("/composites/clients/", StringComparison.Ordinal))
                {
                    return Json(HttpStatusCode.OK, """[{ "id": "p1", "name": "profile.view" }]""");
                }

                if (request.Method != HttpMethod.Get)
                {
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                }

                if (url.Contains("/roles", StringComparison.Ordinal))
                {
                    if (RolesGate is { } gate)
                    {
                        string snapshot = Roles;
                        await gate;
                        return Json(HttpStatusCode.OK, snapshot);
                    }

                    return Json(HttpStatusCode.OK, Roles);
                }

                return Json(HttpStatusCode.OK, """{ "id": "a2b3805f-2d09-4c35-ab2e-adc8ae75b01c", "username": "79990000001", "enabled": true }""");
            }

            if (request.Method == HttpMethod.Get)
            {
                return Json(HttpStatusCode.OK, url.EndsWith("/certs", StringComparison.Ordinal)
                    ? """{"keys":[]}"""
                    : """{"issuer":"http://localhost:8180/realms/sandbox","token_endpoint":"http://keycloak:8180/realms/sandbox/protocol/openid-connect/token","jwks_uri":"http://keycloak:8180/realms/sandbox/protocol/openid-connect/certs"}""");
            }

            return Json(HttpStatusCode.OK, """{"access_token":"service-token","expires_in":300,"token_type":"Bearer"}""");
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
            new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
