using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Core;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Retention;
using AuthService.Domain.AccountDeletion;
using AuthService.Domain.AuditLog;
using AuthService.Domain.Invitations;
using AuthService.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PlatformAuth;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// Сроки хранения данных (15.4): фоновая очистка по видам данных (журнал действий, устройства входа, приглашения, запросы на удаление аккаунта) — только устаревшее,
/// 0 отключает вид, пачками, без записей в журнал, со счётчиком; таблица политики GET /auth/admin/retention (только админ проекта); неверная настройка не даёт запуститься.
/// Хранилища — в памяти, круг очистки вызывается напрямую.
/// </summary>
public sealed class RetentionTests : IClassFixture<AuthServiceWebFactory>
{
    private const string POLICY = "/auth/admin/retention";
    private const string APP = "manager-1c";

    private static readonly TestUser s_person = new("человек", Guid.NewGuid(), "+79990000801", [AuthModes.CUSTOMER], AuthModes.CUSTOMER);

    private readonly AuthServiceWebFactory _factory;
    private int _sequence;

    public RetentionTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        factory.AuditLog.Reset();
        factory.LoginDevices.Reset();
        factory.Invitations.Reset();
        factory.AccountDeletions.Reset();
        factory.IdentityAdmin.Reset();
        factory.IdentityAdmin.Add(TestUser.AdminInAdminMode, [AuthModes.ADMIN]);
    }

    // ───────────────────────────── очистка ─────────────────────────────

    [Fact]
    public async Task Run_RemovesOnlyExpired_OfEveryKind_KeepsFreshAndPending()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await AddAuditAsync(now.AddDays(-400));
        await AddAuditAsync(now.AddDays(-364));
        _factory.LoginDevices.Add(s_person, "old-session", "Firefox", now.AddDays(-181));
        _factory.LoginDevices.Add(s_person, "new-session", "Chrome", now.AddDays(-179));
        Guid acceptedOld = await InvitationAsync(accept: true, age: 91);
        Guid acceptedNew = await InvitationAsync(accept: true, age: 89);
        Guid revokedOld = await InvitationAsync(revoke: true, age: 91);
        Guid expiredOld = await InvitationAsync(expire: true, age: 100);
        Guid pendingForgotten = await InvitationAsync(age: 100); // ссылка давно истекла, никто не открывал — тоже просрочено
        Guid pendingWaiting = await InvitationAsync(lifetime: TimeSpan.FromDays(365), age: 100); // ссылка ещё действует — ожидает
        Guid pendingFresh = await InvitationAsync();
        Guid completedOld = await DeletionAsync(complete: true, age: 91);
        Guid completedNew = await DeletionAsync(complete: true, age: 89);
        Guid cancelledOld = await DeletionAsync(cancel: true, age: 91);
        Guid blockedMiddle = await DeletionAsync(block: true, age: 120); // остановленные живут 180 дней
        Guid blockedOld = await DeletionAsync(block: true, age: 181);
        Guid pendingDeletion = await DeletionAsync(age: 400);

        IReadOnlyDictionary<string, int> deleted = await RunAsync();

        Assert.Equal(1, deleted[RetentionKinds.AUDIT]);
        Assert.Equal(1, deleted[RetentionKinds.LOGIN_DEVICES]);
        Assert.Equal(4, deleted[RetentionKinds.INVITATIONS]);
        Assert.Equal(3, deleted[RetentionKinds.ACCOUNT_DELETIONS]);
        Assert.Single(_factory.AuditLog.Entries);
        Assert.Equal(["new-session"], _factory.LoginDevices.Devices.Select(device => device.SessionId));
        Assert.Equal(
            new HashSet<Guid> { acceptedNew, pendingWaiting, pendingFresh },
            _factory.Invitations.Items.Select(item => item.Id).ToHashSet());
        Assert.DoesNotContain(_factory.Invitations.Items, item => item.Id == acceptedOld || item.Id == revokedOld || item.Id == expiredOld || item.Id == pendingForgotten);
        Assert.Equal(
            new HashSet<Guid> { completedNew, blockedMiddle, pendingDeletion },
            _factory.AccountDeletions.Items.Select(item => item.Id).ToHashSet());
        Assert.DoesNotContain(_factory.AccountDeletions.Items, item => item.Id == completedOld || item.Id == cancelledOld || item.Id == blockedOld);
    }

    [Fact]
    public async Task Run_ZeroDays_KindIsNotCleaned()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await AddAuditAsync(now.AddDays(-4000));
        _factory.LoginDevices.Add(s_person, "ancient", "Firefox", now.AddDays(-4000));
        await InvitationAsync(accept: true, age: 4000);
        await DeletionAsync(complete: true, age: 4000);
        await DeletionAsync(block: true, age: 4000);

        IReadOnlyDictionary<string, int> deleted = await RunAsync(new RetentionOptions
        {
            AuditDays = 0,
            LoginDeviceDays = 0,
            InvitationDays = 0,
            AccountDeletionDays = 0,
            AccountDeletionBlockedDays = 0,
        });

        Assert.Empty(deleted);
        Assert.Single(_factory.AuditLog.Entries);
        Assert.Single(_factory.LoginDevices.Devices);
        Assert.Single(_factory.Invitations.Items);
        Assert.Equal(2, _factory.AccountDeletions.Items.Count);
    }

    [Fact]
    public async Task Run_AccountDeletions_EachTermIsIndependent()
    {
        await DeletionAsync(complete: true, age: 4000);
        await DeletionAsync(block: true, age: 4000);

        // Завершённые не чистим (0), остановленные — по своему сроку.
        IReadOnlyDictionary<string, int> deleted = await RunAsync(new RetentionOptions { AccountDeletionDays = 0, AccountDeletionBlockedDays = 180 });

        Assert.Equal(1, deleted[RetentionKinds.ACCOUNT_DELETIONS]);
        Assert.Equal(AccountDeletionStatus.Completed, Assert.Single(_factory.AccountDeletions.Items).Status);

        // Наоборот: остановленные не чистим, завершённые — по сроку.
        _factory.AccountDeletions.Reset();
        await DeletionAsync(complete: true, age: 4000);
        await DeletionAsync(block: true, age: 4000);
        await RunAsync(new RetentionOptions { AccountDeletionDays = 90, AccountDeletionBlockedDays = 0 });
        Assert.Equal(AccountDeletionStatus.Blocked, Assert.Single(_factory.AccountDeletions.Items).Status);
    }

    [Fact]
    public async Task Run_ManyExpired_DeletedInBatchesUntilNoneLeft()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        for (int i = 0; i < 7; i++)
        {
            await AddAuditAsync(now.AddDays(-500 - i));
        }

        await AddAuditAsync(now);

        IReadOnlyDictionary<string, int> deleted = await RunAsync(new RetentionOptions { BatchSize = 3 });

        Assert.Equal(7, deleted[RetentionKinds.AUDIT]);
        Assert.Single(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task Run_AuditCleanup_WritesNoAuditEntries()
    {
        await AddAuditAsync(DateTimeOffset.UtcNow.AddDays(-500));
        await AddAuditAsync(DateTimeOffset.UtcNow.AddDays(-1));
        Guid[] before = [.. _factory.AuditLog.Entries.Select(entry => entry.Id)];

        await RunAsync();
        IReadOnlyDictionary<string, int> second = await RunAsync();

        Guid kept = Assert.Single(_factory.AuditLog.Entries).Id;
        Assert.Contains(kept, before);
        Assert.Equal(0, second[RetentionKinds.AUDIT]);
        Assert.Empty(_factory.AuditLog.Events);
    }

    [Fact]
    public async Task Run_OneKindFails_OthersAreStillCleaned_AndNextRunRetries()
    {
        _factory.LoginDevices.Add(s_person, "old", "Firefox", DateTimeOffset.UtcNow.AddDays(-400));
        await AddAuditAsync(DateTimeOffset.UtcNow.AddDays(-500));
        _factory.AuditLog.Broken = true;

        IReadOnlyDictionary<string, int> deleted = await RunAsync();

        Assert.Equal(0, deleted[RetentionKinds.AUDIT]);
        Assert.Equal(1, deleted[RetentionKinds.LOGIN_DEVICES]);
        Assert.Single(_factory.AuditLog.Entries);

        _factory.AuditLog.Broken = false;
        Assert.Equal(1, (await RunAsync())[RetentionKinds.AUDIT]);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task Run_CountsDeletedInMetric_ByKindOnly()
    {
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);
        await AddAuditAsync(DateTimeOffset.UtcNow.AddDays(-500));
        await AddAuditAsync(DateTimeOffset.UtcNow.AddDays(-501));
        _factory.LoginDevices.Add(s_person, "old", "Firefox", DateTimeOffset.UtcNow.AddDays(-400));

        await RunAsync();

        Assert.True(metrics.Sum("retention_deleted", ("kind", "audit")) >= 2);
        Assert.True(metrics.Sum("retention_deleted", ("kind", "login_devices")) >= 1);
        Assert.All(metrics.TagValues("retention_deleted"), value => Assert.Contains(value, RetentionKinds.Cleaned));
    }

    [Fact]
    public async Task Run_RemembersLastRun_ForPolicyTable()
    {
        await AddAuditAsync(DateTimeOffset.UtcNow.AddDays(-500));
        await AddAuditAsync(DateTimeOffset.UtcNow.AddDays(-501));
        await using (AsyncServiceScope scope = _factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<RetentionCleaner>().RunAsync(CancellationToken.None);
        }

        JsonElement audit = RuleOf(await ResultAsync(await SendAsync(POLICY)), "audit");

        Assert.Equal(2, audit.GetProperty("lastDeleted").GetInt32());
        Assert.True(audit.GetProperty("totalDeleted").GetInt64() >= 2);
        Assert.True(DateTimeOffset.UtcNow - audit.GetProperty("lastRunAt").GetDateTimeOffset() < TimeSpan.FromMinutes(1));
    }

    // ───────────────────────────── таблица политики ─────────────────────────────

    [Fact]
    public async Task Policy_ListsEveryKind_WithDefaultsAndSources()
    {
        JsonElement policy = await ResultAsync(await SendAsync(POLICY));

        Assert.False(policy.GetProperty("cleanupEnabled").GetBoolean()); // в тестах очистка по расписанию выключена
        Assert.Equal(0, policy.GetProperty("runEverySeconds").GetInt32());
        (string Kind, int? Days, string Source)[] expected =
        [
            ("audit", 365, "service"),
            ("login_devices", 180, "service"),
            ("invitations", 90, "service"),
            ("account_deletions", 90, "service"),
            ("outbox_delivered", 7, "outbox"),
            ("outbox_dead", 90, "outbox"),
            ("processed_events", 30, "outbox"),
            ("keycloak_events", 30, "keycloak"),
        ];
        Assert.Equal(
            expected,
            policy.GetProperty("rules").EnumerateArray().Select(rule => (
                rule.GetProperty("kind").GetString()!,
                rule.GetProperty("days").ValueKind == JsonValueKind.Null ? (int?)null : rule.GetProperty("days").GetInt32(),
                rule.GetProperty("source").GetString()!)));
        Assert.All(
            policy.GetProperty("rules").EnumerateArray(),
            rule =>
            {
                Assert.False(string.IsNullOrWhiteSpace(rule.GetProperty("title").GetString()));
                Assert.False(string.IsNullOrWhiteSpace(rule.GetProperty("description").GetString()));
            });
        Assert.Equal(JsonValueKind.Null, RuleOf(policy, "audit").GetProperty("lastRunAt").ValueKind);
    }

    [Fact]
    public async Task Policy_KeycloakTerm_ReadFromRealm_RoundedUpToDays()
    {
        _factory.IdentityAdmin.LoginEventsSettings = new LoginEventsSettings(true, 90001);
        Assert.Equal(2, RuleOf(await ResultAsync(await SendAsync(POLICY)), "keycloak_events").GetProperty("days").GetInt32());

        _factory.IdentityAdmin.LoginEventsSettings = new LoginEventsSettings(true, 0);
        JsonElement none = RuleOf(await ResultAsync(await SendAsync(POLICY)), "keycloak_events");
        Assert.Equal(JsonValueKind.Null, none.GetProperty("days").ValueKind);
        Assert.Contains("не удаляются", none.GetProperty("description").GetString(), StringComparison.Ordinal);

        _factory.IdentityAdmin.LoginEventsSettings = new LoginEventsSettings(false, 2592000);
        JsonElement off = RuleOf(await ResultAsync(await SendAsync(POLICY)), "keycloak_events");
        Assert.Equal(JsonValueKind.Null, off.GetProperty("days").ValueKind);
        Assert.Contains("выключен", off.GetProperty("description").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Policy_KeycloakUnavailable_RestStillReturned()
    {
        _factory.IdentityAdmin.EventsUnavailable = true;

        JsonElement policy = await ResultAsync(await SendAsync(POLICY));

        JsonElement keycloak = RuleOf(policy, "keycloak_events");
        Assert.Equal(JsonValueKind.Null, keycloak.GetProperty("days").ValueKind);
        Assert.Contains("не удалось", keycloak.GetProperty("description").GetString(), StringComparison.Ordinal);
        Assert.Equal(365, RuleOf(policy, "audit").GetProperty("days").GetInt32());
    }

    [Fact]
    public async Task Policy_ZeroTerm_ShownAsNotDeleted()
    {
        using WebApplicationFactory<Program> custom = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Retention:AuditDays", "0");
            builder.UseSetting("Retention:RunEverySeconds", "30");
        });
        using HttpClient client = custom.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _factory.CreateToken(TestUser.AdminInAdminMode));

        JsonElement policy = await ResultAsync(await client.GetAsync(new Uri(POLICY, UriKind.Relative)));

        Assert.Equal(JsonValueKind.Null, RuleOf(policy, "audit").GetProperty("days").ValueKind);
        Assert.True(policy.GetProperty("cleanupEnabled").GetBoolean());
        Assert.Equal(30, policy.GetProperty("runEverySeconds").GetInt32());
    }

    public static TheoryData<string> NotProjectAdmins => new() { "manager", "admin-in-customer-mode", "customer" };

    [Theory]
    [MemberData(nameof(NotProjectAdmins))]
    public async Task NotProjectAdmin_Forbidden(string who)
    {
        TestUser caller = who switch
        {
            "manager" => TestUser.ManagerInManagerMode,
            "admin-in-customer-mode" => TestUser.AdminInCustomerMode,
            _ => TestUser.Customer,
        };

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(POLICY, caller)).StatusCode);
    }

    [Fact]
    public async Task Anonymous_Unauthorized()
    {
        using HttpClient client = _factory.CreateClientFor(null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri(POLICY, UriKind.Relative))).StatusCode);
    }

    // ───────────────────────────── настройка ─────────────────────────────

    [Theory]
    [InlineData("Retention:AuditDays", "-1")]
    [InlineData("Retention:LoginDeviceDays", "-5")]
    [InlineData("Retention:InvitationDays", "36501")]
    [InlineData("Retention:AccountDeletionDays", "-1")]
    [InlineData("Retention:AccountDeletionBlockedDays", "-1")]
    [InlineData("Retention:RunEveryMinutes", "-1")]
    [InlineData("Retention:RunEverySeconds", "-1")]
    [InlineData("Retention:BatchSize", "0")]
    public void InvalidSetting_IsRejectedByValidator(string key, string value)
    {
        // Настройка из конфигурации → те же параметры → проверка запуска (ValidateOnStart). Сам старт хоста не гоняем: при отказе хост
        // освобождает провайдер сервисов, и тест на нём плавает (ObjectDisposedException в CI).
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();
        RetentionOptions options = configuration.GetSection(RetentionOptions.SECTION_NAME).Get<RetentionOptions>() ?? new RetentionOptions();

        ValidateOptionsResult result = new RetentionOptionsValidator().Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(key, string.Join(' ', result.Failures ?? []), StringComparison.Ordinal);
    }

    [Fact]
    public void Options_ValidatorIsRegistered()
    {
        IConfiguration configuration = new ConfigurationBuilder().Build();

        ServiceCollection services = [];
        services.AddCore(configuration);

        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IValidateOptions<RetentionOptions>));
    }

    [Fact]
    public void Options_Validator_ZeroIsAllowed_NegativeIsNot()
    {
        var validator = new RetentionOptionsValidator();

        Assert.True(validator.Validate(null, new RetentionOptions()).Succeeded);
        Assert.True(validator.Validate(null, new RetentionOptions { AuditDays = 0, RunEveryMinutes = 0, RunEverySeconds = 0 }).Succeeded);
        ValidateOptionsResult failed = validator.Validate(null, new RetentionOptions { AuditDays = -1, InvitationDays = -2, BatchSize = 0 });
        Assert.True(failed.Failed);
        Assert.Equal(3, failed.Failures!.Count());
    }

    [Fact]
    public void Options_Interval_SecondsOverrideMinutes_ZeroMeansOff()
    {
        Assert.Equal(TimeSpan.FromHours(1), new RetentionOptions().Interval);
        Assert.Equal(TimeSpan.FromSeconds(5), new RetentionOptions { RunEverySeconds = 5 }.Interval);
        Assert.Equal(TimeSpan.FromMinutes(10), new RetentionOptions { RunEveryMinutes = 10 }.Interval);
        Assert.Null(new RetentionOptions { RunEveryMinutes = 0 }.Interval);
    }

    // ───────────────────────────── помощники ─────────────────────────────

    private Task<IReadOnlyDictionary<string, int>> RunAsync(RetentionOptions? options = null) =>
        new RetentionCleaner(
            _factory.AuditLog,
            _factory.LoginDevices,
            _factory.Invitations,
            _factory.AccountDeletions,
            Options.Create(options ?? new RetentionOptions()),
            new RetentionState(),
            TimeProvider.System,
            NullLogger<RetentionCleaner>.Instance).RunAsync(CancellationToken.None);

    private Task AddAuditAsync(DateTimeOffset at) =>
        _factory.AuditLog.RecordAsync(
            AuditEntry.Create(at, AuditActions.USER_RESTRICTION_CHANGED, "user", Guid.NewGuid(), null, "{}", null, null, null, null),
            [],
            CancellationToken.None);

    private async Task<Guid> InvitationAsync(bool accept = false, bool revoke = false, bool expire = false, int age = 0, TimeSpan? lifetime = null)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var invitation = Invitation.Create(
            now, APP, ["manager"], InvitationChannel.Email, $"person{Interlocked.Increment(ref _sequence)}@example.com", new string('a', Invitation.TOKEN_HASH_LENGTH),
            lifetime ?? TimeSpan.FromDays(7), null, null);
        await _factory.Invitations.AddAsync(invitation, CancellationToken.None);
        if (accept)
        {
            await _factory.Invitations.TryAcceptAsync(invitation.Id, Guid.NewGuid(), now, CancellationToken.None);
        }

        if (revoke)
        {
            await _factory.Invitations.TryRevokeAsync(invitation.Id, now, CancellationToken.None);
        }

        _factory.Invitations.Age(invitation.Id, TimeSpan.FromDays(age));
        if (expire)
        {
            await _factory.Invitations.TryExpireAsync(invitation.Id, now, CancellationToken.None); // срок ссылки уже вышел (состарили)
        }

        return invitation.Id;
    }

    private async Task<Guid> DeletionAsync(bool complete = false, bool cancel = false, bool block = false, int age = 0)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid user = Guid.NewGuid();
        var request = AccountDeletionRequest.Create(user, now, TimeSpan.FromDays(14));
        await _factory.AccountDeletions.AddAsync(request, CancellationToken.None);
        if (complete)
        {
            await _factory.AccountDeletions.TryCompleteAsync(request.Id, now, CancellationToken.None);
        }

        if (cancel)
        {
            await _factory.AccountDeletions.TryCancelAsync(user, now, CancellationToken.None);
        }

        if (block)
        {
            await _factory.AccountDeletions.TryBlockAsync(request.Id, [APP], now, CancellationToken.None);
        }

        _factory.AccountDeletions.Age(request.Id, TimeSpan.FromDays(age));
        return request.Id;
    }

    private async Task<HttpResponseMessage> SendAsync(string url, TestUser? caller = null)
    {
        using HttpClient client = _factory.CreateClientFor(caller ?? TestUser.AdminInAdminMode);
        return await client.GetAsync(new Uri(url, UriKind.Relative));
    }

    private static async Task<JsonElement> ResultAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("result").Clone();
    }

    private static JsonElement RuleOf(JsonElement policy, string kind) =>
        policy.GetProperty("rules").EnumerateArray().Single(rule => rule.GetProperty("kind").GetString() == kind);
}
