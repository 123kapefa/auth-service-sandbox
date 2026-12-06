using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Core;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.AccountDeletion;
using AuthService.Core.Features.Events;
using AuthService.Domain.AccountDeletion;
using AuthService.Domain.AuditLog;
using AuthService.Domain.Events;
using AuthService.Domain.Invitations;
using AuthService.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PlatformAuth;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// Удаление аккаунта самим человеком (15.3): запрос (недавний вход, подтверждение, последний админ приложения), состояние, отмена; по сроку фоновый круг
/// удаляет пользователя, убирает данные сервиса, обезличивает журнал и ставит user.deleted подписчикам один раз. С подставным Keycloak и хранилищами в памяти.
/// </summary>
public sealed class AccountDeletionTests : IClassFixture<AuthServiceWebFactory>
{
    private const string URL = "/me/account-deletion";
    private const string EMAIL = "person@example.com";

    private static readonly TestUser s_person = new("человек", Guid.NewGuid(), "+79990000777", [AuthModes.CUSTOMER], AuthModes.CUSTOMER);
    private static readonly TestUser s_admin = new("админ", Guid.NewGuid(), "+79990000778", [AuthModes.CUSTOMER, AuthModes.ADMIN], AuthModes.ADMIN);
    private static readonly TestUser s_secondAdmin = new("второй админ", Guid.NewGuid(), "+79990000779", [AuthModes.CUSTOMER, AuthModes.ADMIN], AuthModes.ADMIN);

    private readonly AuthServiceWebFactory _factory;
    private readonly FakeIdentityAdmin _keycloak;

    public AccountDeletionTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        _keycloak = factory.IdentityAdmin;
        _keycloak.Reset();
        factory.AuditLog.Reset();
        factory.AccountDeletions.Reset();
        factory.Subscriptions.Reset();
        factory.ExternalEvents.Reset();
        factory.Invitations.Reset();
        factory.LoginDevices.Reset();
        factory.Revocations.Reset();
        factory.Outbox.Reset();
        _keycloak.Add(s_person, [], email: EMAIL, emailVerified: true);
        _keycloak.Add(s_admin, [AuthModes.ADMIN]);
    }

    // ───────────────────────────── кабинет ─────────────────────────────

    [Fact]
    public async Task Get_NoRequest_None_WithGraceDays()
    {
        JsonElement state = await ResultAsync(await GetAsync(s_person));

        Assert.Equal("none", state.GetProperty("status").GetString());
        Assert.Equal(14, state.GetProperty("graceDays").GetInt32());
        Assert.Equal(JsonValueKind.Null, state.GetProperty("scheduledAt").ValueKind);
    }

    [Fact]
    public async Task Get_Anonymous_Unauthorized()
    {
        using HttpClient client = _factory.CreateClientFor(null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri(URL, UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task Request_RecentLogin_Confirmed_ScheduledInFourteenDays_AccountKeepsWorking_AuditedWithoutPersonalData()
    {
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);

        JsonElement state = await ResultAsync(await RequestAsync(s_person));

        Assert.Equal("pending", state.GetProperty("status").GetString());
        Assert.InRange((state.GetProperty("scheduledAt").GetDateTimeOffset() - DateTimeOffset.UtcNow).TotalDays, 13.99, 14.01);
        Assert.Equal("pending", (await ResultAsync(await GetAsync(s_person))).GetProperty("status").GetString());
        Assert.Empty(_keycloak.DeletedUsers); // до срока аккаунт на месте
        Assert.True((await _keycloak.GetUserAsync(s_person.Id, default)).IsSuccess);
        AuditEntry entry = Assert.Single(_factory.AuditLog.Entries);
        Assert.Equal((AuditActions.ACCOUNT_DELETION_REQUESTED, s_person.Id, s_person.Id), (entry.Action, entry.ObjectId, entry.ActorId));
        Assert.Null(entry.ObjectName);
        Assert.Null(entry.ActorName);
        AssertNoPersonalData(entry.Changes);
        Assert.True(metrics.Sum("account_deletions", ("result", "requested")) >= 1);
    }

    [Fact]
    public async Task Request_NotConfirmed_ValidationError_NothingStored()
    {
        await AssertErrorAsync(await RequestAsync(s_person, confirmed: false), HttpStatusCode.BadRequest, "account_deletion.confirmation_required");
        await AssertErrorAsync(await RequestAsync(s_person, confirmed: null), HttpStatusCode.BadRequest, "account_deletion.confirmation_required");

        Assert.Empty(_factory.AccountDeletions.Items);
    }

    [Fact]
    public async Task Request_LoginOlderThanFiveMinutes_NeedsReauthentication_NothingStored()
    {
        await AssertErrorAsync(
            await RequestAsync(s_person, loggedInAgo: TimeSpan.FromMinutes(6)), HttpStatusCode.Forbidden, "auth.reauthentication_required");

        Assert.Empty(_factory.AccountDeletions.Items);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task Request_Twice_KeepsTheFirstDate_OneRecord()
    {
        DateTimeOffset first = (await ResultAsync(await RequestAsync(s_person))).GetProperty("scheduledAt").GetDateTimeOffset();
        await Task.Delay(20);

        DateTimeOffset second = (await ResultAsync(await RequestAsync(s_person))).GetProperty("scheduledAt").GetDateTimeOffset();

        Assert.Equal(first, second);
        Assert.Single(_factory.AccountDeletions.Items);
        Assert.Single(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task Cancel_BeforeDeadline_NoneAgain_AuditedAndCanRequestAgain()
    {
        await RequestAsync(s_person);

        JsonElement cancelled = await ResultAsync(await CancelAsync(s_person));

        Assert.Equal("none", cancelled.GetProperty("status").GetString());
        Assert.Contains(_factory.AuditLog.Entries, entry => entry.Action == AuditActions.ACCOUNT_DELETION_CANCELLED && entry.ObjectId == s_person.Id);
        Assert.Equal("pending", (await ResultAsync(await RequestAsync(s_person))).GetProperty("status").GetString()); // повторный запрос после отмены
        Assert.Equal(2, _factory.AccountDeletions.Items.Count);
    }

    [Fact]
    public async Task Cancel_NoRequest_JustNone()
    {
        Assert.Equal("none", (await ResultAsync(await CancelAsync(s_person))).GetProperty("status").GetString());
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task Cancel_AccountIsBeingDeleted_Conflict()
    {
        await RequestAsync(s_person);
        _factory.AccountDeletions.SetScheduledAt(s_person.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        await _factory.AccountDeletions.ClaimDueAsync(10, TimeSpan.FromMinutes(5), DateTimeOffset.UtcNow, default); // обработчик взял запрос

        await AssertErrorAsync(await CancelAsync(s_person), HttpStatusCode.Conflict, "account_deletion.in_progress");
    }

    [Fact]
    public async Task Request_OnlyAdminOfApp_Refused_WithAppNameAndWhatToDo()
    {
        _keycloak.Reset();
        _keycloak.Add(s_admin, [AuthModes.ADMIN]);

        HttpResponseMessage response = await RequestAsync(s_admin);

        await AssertErrorAsync(response, HttpStatusCode.Conflict, "account_deletion.last_admin");
        string message = (await ErrorAsync(response)).GetProperty("message").GetString()!;
        Assert.Contains("Приложение sandbox-api", message, StringComparison.Ordinal);
        Assert.Contains("Передайте права", message, StringComparison.Ordinal);
        Assert.Empty(_factory.AccountDeletions.Items);
    }

    [Fact]
    public async Task Request_AnotherEnabledAdminExists_Allowed()
    {
        _keycloak.Add(s_secondAdmin, [AuthModes.ADMIN]);

        Assert.Equal("pending", (await ResultAsync(await RequestAsync(s_admin))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Request_AnotherAdminIsBlocked_DoesNotCount()
    {
        _keycloak.Add(s_secondAdmin, [AuthModes.ADMIN], enabled: false);

        await AssertErrorAsync(await RequestAsync(s_admin), HttpStatusCode.Conflict, "account_deletion.last_admin");
    }

    [Fact]
    public async Task Request_OnlyAdminOfSecondApp_ListsThatApp()
    {
        _keycloak.Add(s_secondAdmin, [AuthModes.ADMIN]); // в sandbox-api админов двое
        _keycloak.SetAppRoles(s_admin, FakeIdentityAdmin.MANAGER_1C, "admin"); // а в «Менеджере 1С» — он один

        HttpResponseMessage response = await RequestAsync(s_admin);

        await AssertErrorAsync(response, HttpStatusCode.Conflict, "account_deletion.last_admin");
        string message = (await ErrorAsync(response)).GetProperty("message").GetString()!;
        Assert.Contains("Приложение manager-1c", message, StringComparison.Ordinal);
        Assert.DoesNotContain("sandbox-api", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Request_NotPrivilegedRoleOnly_IsNotAnAdmin()
    {
        _keycloak.Add(TestUser.ManagerInManagerMode, [AuthModes.MANAGER]); // менеджер: users.block, но не управление ролями

        Assert.Equal("pending", (await ResultAsync(await RequestAsync(TestUser.ManagerInManagerMode))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task AdminCard_ShowsScheduledDeletion()
    {
        DateTimeOffset scheduled = (await ResultAsync(await RequestAsync(s_person))).GetProperty("scheduledAt").GetDateTimeOffset();
        using HttpClient admin = _factory.CreateClientFor(TestUser.AdminInAdminMode);

        JsonElement card = await ResultAsync(await admin.GetAsync(new Uri($"/auth/admin/users/{s_person.Id}", UriKind.Relative)));
        Assert.Equal(scheduled, card.GetProperty("deletionScheduledAt").GetDateTimeOffset());

        await CancelAsync(s_person);
        card = await ResultAsync(await admin.GetAsync(new Uri($"/auth/admin/users/{s_person.Id}", UriKind.Relative)));
        Assert.Equal(JsonValueKind.Null, card.GetProperty("deletionScheduledAt").ValueKind);
    }

    // ───────────────────────────── удаление по сроку ─────────────────────────────

    [Fact]
    public async Task Due_DeletesUser_CompletesRequest_QueuesUserDeletedOnce_AuditsWithoutPersonalData()
    {
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);
        EventSubscription subscription = await SubscribeAsync();
        await RequestAsync(s_person);
        MakeDue(s_person);

        Assert.Equal(1, await RunAsync());

        Assert.Equal([s_person.Id], _keycloak.DeletedUsers);
        Assert.False((await _keycloak.GetUserAsync(s_person.Id, default)).IsSuccess);
        AccountDeletionRequest request = Assert.Single(_factory.AccountDeletions.Items);
        Assert.Equal((AccountDeletionStatus.Completed, true), (request.Status, request.FinishedAt is not null));
        OutboxEvent queued = Assert.Single(_factory.ExternalEvents.Queued);
        Assert.Equal(EventTypes.USER_DELETED, queued.Type);
        JsonElement payload = JsonDocument.Parse(queued.PayloadJson).RootElement;
        Assert.Equal((subscription.Id, s_person.Id), (payload.GetProperty("subscriptionId").GetGuid(), payload.GetProperty("userId").GetGuid()));
        Assert.Equal("self_service", payload.GetProperty("data").GetProperty("source").GetString());
        AuditEntry deleted = Assert.Single(_factory.AuditLog.Entries, entry => entry.Action == AuditActions.ACCOUNT_DELETED);
        Assert.Equal(s_person.Id, deleted.ObjectId);
        Assert.Null(deleted.ObjectName);
        Assert.Null(deleted.ActorName);
        AssertNoPersonalData(deleted.Changes);
        Assert.All(_factory.AuditLog.Entries, entry => AssertNoPersonalData(entry.Changes));
        AssertNoPersonalData(queued.PayloadJson);
        Assert.True(metrics.Sum("account_deletions", ("result", "completed")) >= 1);

        Assert.Equal(0, await RunAsync()); // дальше делать нечего
        Assert.Single(_factory.ExternalEvents.Queued);
    }

    [Fact]
    public async Task NotDueYet_NothingHappens()
    {
        await SubscribeAsync();
        await RequestAsync(s_person);

        Assert.Equal(0, await RunAsync());

        Assert.Empty(_keycloak.DeletedUsers);
        Assert.Empty(_factory.ExternalEvents.Queued);
    }

    [Fact]
    public async Task Cancelled_IsNotDeleted_EvenWhenOldDeadlinePassed()
    {
        await SubscribeAsync();
        await RequestAsync(s_person);
        MakeDue(s_person);
        await CancelAsync(s_person);

        Assert.Equal(0, await RunAsync());

        Assert.Empty(_keycloak.DeletedUsers);
    }

    [Fact]
    public async Task TwoReplicasAtOnce_OneDeletion_OneEvent_OneAuditEntry()
    {
        await SubscribeAsync();
        await RequestAsync(s_person);
        MakeDue(s_person);

        int[] taken = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => RunAsync()));

        Assert.Equal(1, taken.Sum());
        Assert.Single(_keycloak.DeletedUsers);
        Assert.Single(_factory.ExternalEvents.Queued);
        Assert.Single(_factory.AuditLog.Entries, entry => entry.Action == AuditActions.ACCOUNT_DELETED);
    }

    [Fact]
    public async Task LastAdminAtDeadline_NotDeleted_RequestBlocked_AuditedAndVisibleToPerson()
    {
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);
        _keycloak.Add(s_secondAdmin, [AuthModes.ADMIN]);
        await SubscribeAsync();
        await RequestAsync(s_admin); // запрос принят: второй админ есть
        MakeDue(s_admin);
        _keycloak.Add(s_secondAdmin, []); // за 14 дней второго админа лишили роли — s_admin остался единственным

        Assert.Equal(1, await RunAsync());

        Assert.Empty(_keycloak.DeletedUsers);
        Assert.Empty(_factory.ExternalEvents.Queued);
        Assert.Equal(AccountDeletionStatus.Blocked, Assert.Single(_factory.AccountDeletions.Items).Status);
        AuditEntry blocked = Assert.Single(_factory.AuditLog.Entries, entry => entry.Action == AuditActions.ACCOUNT_DELETION_BLOCKED);
        Assert.Equal(s_admin.Id, blocked.ObjectId);
        using JsonDocument blockedChanges = JsonDocument.Parse(blocked.Changes);
        Assert.Equal("last_admin", blockedChanges.RootElement.GetProperty("reason").GetString());
        Assert.Equal(["Приложение sandbox-api"], blockedChanges.RootElement.GetProperty("apps").EnumerateArray().Select(item => item.GetString()!).ToArray());
        Assert.True(metrics.Sum("account_deletions", ("result", "blocked")) >= 1);
        JsonElement state = await ResultAsync(await GetAsync(s_admin));
        Assert.Equal("blocked", state.GetProperty("status").GetString());
        Assert.Equal(["Приложение sandbox-api"], state.GetProperty("blockedApps").EnumerateArray().Select(item => item.GetString()!).ToArray());
        Assert.Equal(0, await RunAsync()); // остановленный запрос больше не берётся
    }

    [Fact]
    public async Task OwnerProtectedAfterTheRequest_NotDeletedAtDeadline_Blocked_WithOwnerReason()
    {
        _keycloak.Add(s_secondAdmin, [AuthModes.ADMIN]);
        await RequestAsync(s_admin);
        MakeDue(s_admin);
        _keycloak.Add(s_admin, [AuthModes.ADMIN], ownerProtected: true); // защиту поставили скриптом уже после запроса (ADR 0035)

        Assert.Equal(1, await RunAsync());

        Assert.Empty(_keycloak.DeletedUsers);
        Assert.Equal(AccountDeletionStatus.Blocked, Assert.Single(_factory.AccountDeletions.Items).Status);
        AuditEntry blocked = Assert.Single(_factory.AuditLog.Entries, entry => entry.Action == AuditActions.ACCOUNT_DELETION_BLOCKED);
        using JsonDocument changes = JsonDocument.Parse(blocked.Changes);
        Assert.Equal("owner_protected", changes.RootElement.GetProperty("reason").GetString());
        Assert.Equal(0, await RunAsync());
    }

    [Fact]
    public async Task KeycloakUnavailable_RequestStaysForNextRound_ThenDeletedWithOneEvent()
    {
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);
        await SubscribeAsync();
        await RequestAsync(s_person);
        MakeDue(s_person);
        _keycloak.DeleteUnavailable = true;

        await RunAsync();

        Assert.Equal(AccountDeletionStatus.Pending, Assert.Single(_factory.AccountDeletions.Items).Status);
        Assert.Empty(_factory.ExternalEvents.Queued);
        Assert.True(metrics.Sum("account_deletions", ("result", "error")) >= 1);

        _keycloak.DeleteUnavailable = false;
        Assert.Equal(0, await RunAsync()); // пауза после сбоя: тот же запрос сразу не берётся
        _factory.AccountDeletions.ClearBackoff(s_person.Id);
        Assert.Equal(1, await RunAsync());
        Assert.Single(_keycloak.DeletedUsers);
        Assert.Single(_factory.ExternalEvents.Queued);
    }

    [Fact]
    public async Task UserAlreadyGone_RequestIsCompleted_EventStillQueued()
    {
        await SubscribeAsync();
        await RequestAsync(s_person);
        MakeDue(s_person);
        await _keycloak.DeleteUserAsync(s_person.Id, default); // прошлый круг упал после удаления в Keycloak
        _keycloak.DeletedUsers.Clear();

        Assert.Equal(1, await RunAsync());

        Assert.Equal(AccountDeletionStatus.Completed, Assert.Single(_factory.AccountDeletions.Items).Status);
        Assert.Single(_factory.ExternalEvents.Queued);
    }

    [Fact]
    public async Task KeycloakPollerSeesTheDeletionToo_NoSecondEvent()
    {
        await SubscribeAsync();
        KeycloakEventsPoller poller = CreatePoller();
        await poller.PollOnceAsync(default); // первый опрос запоминает «сейчас»
        await RequestAsync(s_person);
        MakeDue(s_person);
        await RunAsync();

        _keycloak.AdminEvents.Add(new AdminEvent(DateTimeOffset.UtcNow, "DELETE", "USER", $"users/{s_person.Id}"));
        _keycloak.LoginEvents.Add(new LoginEvent(DateTimeOffset.UtcNow, "DELETE_ACCOUNT", s_person.Id, "10.0.0.1", "sandbox-bff", null, null, null, null));
        await poller.PollOnceAsync(default);
        await CreatePoller().PollOnceAsync(default);

        Assert.Single(_factory.ExternalEvents.Queued);
    }

    [Fact]
    public async Task PollerWasFirst_SelfDeletionDoesNotQueueSecondEvent()
    {
        await SubscribeAsync();
        await RequestAsync(s_person);
        MakeDue(s_person);
        await _factory.ExternalEvents.RecordAsync(UserEvents.DeletedFingerprint(s_person.Id), DateTimeOffset.UtcNow, [new OutboxEvent(EventTypes.USER_DELETED, "k", "{}")], default);

        await RunAsync();

        Assert.Single(_factory.ExternalEvents.Queued);
        Assert.Equal(AccountDeletionStatus.Completed, Assert.Single(_factory.AccountDeletions.Items).Status);
    }

    [Fact]
    public async Task Deletion_RemovesServiceData_AndAnonymizesJournal()
    {
        Guid inviter = Guid.NewGuid();
        Invitation toPhone = Invitation.Create(DateTimeOffset.UtcNow, "manager-1c", ["operator"], InvitationChannel.Phone, "79990000777", Invitation.Hash("t1"), TimeSpan.FromDays(7), inviter, "Админ");
        Invitation toEmail = Invitation.Create(DateTimeOffset.UtcNow, "manager-1c", ["operator"], InvitationChannel.Email, EMAIL, Invitation.Hash("t2"), TimeSpan.FromDays(7), inviter, "Админ");
        Invitation toOther = Invitation.Create(DateTimeOffset.UtcNow, "manager-1c", ["operator"], InvitationChannel.Email, "other@example.com", Invitation.Hash("t3"), TimeSpan.FromDays(7), s_person.Id, "+79990000777");
        foreach (Invitation invitation in new[] { toPhone, toEmail, toOther })
        {
            await _factory.Invitations.AddAsync(invitation, default);
        }

        _factory.LoginDevices.Add(s_person, "s-1", "Mozilla/5.0");
        _factory.LoginDevices.Add(TestUser.Customer, "s-2", "Mozilla/5.0");
        await _factory.AuditLog.RecordAsync(Entry(AuditActions.USER_PHONE_CHANGED, s_person.Id, "79990000777", "{\"old\":\"+79990000111\",\"new\":\"+79990000777\"}", actorId: s_person.Id, actorName: "+79990000777"), [], default);
        await _factory.AuditLog.RecordAsync(Entry(AuditActions.INVITATION_CREATED, toPhone.Id, "79990000777", "{\"app\":\"manager-1c\"}", actorId: inviter, actorName: "+79991112233"), [], default);
        await _factory.AuditLog.RecordAsync(Entry(AuditActions.USER_RESTRICTION_CHANGED, s_person.Id, "79990000777", "{\"reason\":\"спам\"}", actorId: inviter, actorName: "+79991112233"), [], default);
        await RequestAsync(s_person);
        MakeDue(s_person);

        await RunAsync();

        Assert.Equal(["other@example.com"], _factory.Invitations.Items.Select(item => item.Address).ToArray()); // на его адреса и принятые им — удалены
        Assert.Null(Assert.Single(_factory.Invitations.Items).InvitedByName); // созданное им осталось, но без имени
        Assert.Equal(["s-2"], _factory.LoginDevices.Devices.Select(device => device.SessionId).ToArray());
        AuditEntry phone = Assert.Single(_factory.AuditLog.Entries, entry => entry.Action == AuditActions.USER_PHONE_CHANGED);
        Assert.Equal(("{}", null, null), (phone.Changes, phone.ObjectName, phone.ActorName));
        AuditEntry created = Assert.Single(_factory.AuditLog.Entries, entry => entry.Action == AuditActions.INVITATION_CREATED);
        Assert.Null(created.ObjectName); // адрес приглашения стёрт
        Assert.Equal("+79991112233", created.ActorName); // а имя пригласившего (другого человека) осталось
        AuditEntry restriction = Assert.Single(_factory.AuditLog.Entries, entry => entry.Action == AuditActions.USER_RESTRICTION_CHANGED);
        Assert.Null(restriction.ObjectName);
        Assert.Equal("+79991112233", restriction.ActorName);
        Assert.All(_factory.AuditLog.Entries, entry => Assert.DoesNotContain("79990000777", $"{entry.ObjectName}{entry.ActorName}{entry.Changes}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NoSubscribers_StillDeleted()
    {
        await RequestAsync(s_person);
        MakeDue(s_person);

        await RunAsync();

        Assert.Single(_keycloak.DeletedUsers);
        Assert.Empty(_factory.ExternalEvents.Queued);
        Assert.Equal(1, _factory.ExternalEvents.Fingerprints);
    }

    // ───────────────────────────── ревью 15.3: отзыв, порядок, отмена, админы, очередь ─────────────────────────────

    [Fact]
    public async Task Due_RevokesTokensAndSessionsOfDeletedUser_OnlyAfterTheDeletion()
    {
        _keycloak.AddSession(s_person, "sid-1");
        await RequestAsync(s_person);
        MakeDue(s_person);
        _keycloak.DeleteUnavailable = true;

        await RunAsync();

        Assert.False(_factory.Revocations.HasUser(s_person.Id)); // Keycloak не удалил — доступ человека не трогаем
        Assert.False(_factory.Revocations.HasSession("sid-1"));

        _keycloak.DeleteUnavailable = false;
        _factory.AccountDeletions.ClearBackoff(s_person.Id);
        _factory.AccountDeletions.ExpireLease(s_person.Id);
        await RunAsync();

        Assert.Single(_keycloak.DeletedUsers);
        Assert.True(_factory.Revocations.HasUser(s_person.Id));
        Assert.True(_factory.Revocations.HasSession("sid-1"));
    }

    [Fact]
    public async Task RevocationFails_DeletionStillCompletes_EventQueued_NoRetry()
    {
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);
        await SubscribeAsync();
        await RequestAsync(s_person);
        MakeDue(s_person);
        _factory.Revocations.WritesBroken = true; // Redis недоступен

        await RunAsync();

        Assert.Equal([s_person.Id], _keycloak.DeletedUsers);
        Assert.Equal(AccountDeletionStatus.Completed, Assert.Single(_factory.AccountDeletions.Items).Status);
        Assert.Single(_factory.ExternalEvents.Queued);
        Assert.True(metrics.Sum("account_deletions", ("result", "revoke_error")) >= 1);
    }

    [Fact]
    public async Task KeycloakDown_ServiceDataStaysUntouched_ThenCancelRefused_AndDeletionFinishesLater()
    {
        Guid inviter = Guid.NewGuid();
        Invitation toPhone = Invitation.Create(DateTimeOffset.UtcNow, "manager-1c", ["operator"], InvitationChannel.Phone, "79990000777", Invitation.Hash("t1"), TimeSpan.FromDays(7), inviter, "Админ");
        await _factory.Invitations.AddAsync(toPhone, default);
        _factory.LoginDevices.Add(s_person, "s-1", "Mozilla/5.0");
        await _factory.AuditLog.RecordAsync(Entry(AuditActions.USER_PHONE_CHANGED, s_person.Id, "79990000777", "{\"new\":\"+79990000777\"}", actorId: s_person.Id, actorName: "+79990000777"), [], default);
        await RequestAsync(s_person);
        MakeDue(s_person);
        _keycloak.DeleteUnavailable = true;

        await RunAsync();

        // Раньше данные стирались до Keycloak: упал Keycloak — аккаунт жив, а приглашения, устройства и имена в журнале уже стёрты.
        Assert.Single(_factory.Invitations.Items);
        Assert.Single(_factory.LoginDevices.Devices);
        Assert.Equal("79990000777", Assert.Single(_factory.AuditLog.Entries, entry => entry.Action == AuditActions.USER_PHONE_CHANGED).ObjectName);
        Assert.True((await _keycloak.GetUserAsync(s_person.Id, default)).IsSuccess);

        // Запрос ушёл за точку невозврата: отмену не принимаем, иначе при неясном исходе удаления можно «отменить» уже удалённый аккаунт.
        _factory.AccountDeletions.ExpireLease(s_person.Id);
        await AssertErrorAsync(await CancelAsync(s_person), HttpStatusCode.Conflict, "account_deletion.in_progress");

        _keycloak.DeleteUnavailable = false;
        _factory.AccountDeletions.ClearBackoff(s_person.Id);
        await RunAsync();
        Assert.Equal([s_person.Id], _keycloak.DeletedUsers);
        Assert.Empty(_factory.Invitations.Items);
        Assert.Empty(_factory.LoginDevices.Devices);
    }

    [Fact]
    public async Task ErasureFailsAfterKeycloakDeletion_NextRoundGoesTheGonePath_AndFinishesWithOneEvent()
    {
        await SubscribeAsync();
        Guid inviter = Guid.NewGuid();
        _factory.LoginDevices.Add(s_person, "s-1", "Mozilla/5.0");
        await RequestAsync(s_person);
        MakeDue(s_person);
        _factory.Outbox.FailAnonymize = true; // стирание падает уже после удаления в Keycloak

        await RunAsync();

        Assert.Equal([s_person.Id], _keycloak.DeletedUsers);
        Assert.Equal(AccountDeletionStatus.Pending, Assert.Single(_factory.AccountDeletions.Items).Status);
        Assert.Empty(_factory.ExternalEvents.Queued);

        // Человек уже удалён: отменить нельзя (даже когда аренда истекла), иначе запрос стал бы «отменённым» без события.
        _factory.AccountDeletions.ExpireLease(s_person.Id);
        await AssertErrorAsync(await CancelAsync(s_person), HttpStatusCode.Conflict, "account_deletion.in_progress");
        Assert.Equal(0, await RunAsync()); // пауза после сбоя

        _factory.Outbox.FailAnonymize = false;
        _factory.AccountDeletions.ClearBackoff(s_person.Id);
        Assert.Equal(1, await RunAsync()); // пользователя уже нет: стирание по id, событие, завершение

        Assert.Single(_keycloak.DeletedUsers);
        Assert.Equal(AccountDeletionStatus.Completed, Assert.Single(_factory.AccountDeletions.Items).Status);
        Assert.Single(_factory.ExternalEvents.Queued);
        Assert.Empty(_factory.LoginDevices.Devices);
        Assert.NotEqual(Guid.Empty, inviter);
    }

    [Fact]
    public async Task CancelledDuringLongAdminCheck_UserIsNotDeleted_NoEvent_DataIntact()
    {
        await SubscribeAsync();
        _factory.LoginDevices.Add(s_person, "s-1", "Mozilla/5.0");
        await RequestAsync(s_person);
        MakeDue(s_person);
        // Проверка «последний админ» дольше аренды: за это время аренда истекла, и отмена прошла.
        _keycloak.OnClientsRead = () =>
        {
            _factory.AccountDeletions.ForceCancel(s_person.Id, DateTimeOffset.UtcNow);
            return Task.CompletedTask;
        };

        await RunAsync();

        Assert.Empty(_keycloak.DeletedUsers);
        Assert.True((await _keycloak.GetUserAsync(s_person.Id, default)).IsSuccess);
        Assert.Equal(AccountDeletionStatus.Cancelled, Assert.Single(_factory.AccountDeletions.Items).Status);
        Assert.Empty(_factory.ExternalEvents.Queued);
        Assert.Single(_factory.LoginDevices.Devices);
        Assert.False(_factory.Revocations.HasUser(s_person.Id));
        Assert.DoesNotContain(_factory.AuditLog.Entries, entry => entry.Action == AuditActions.ACCOUNT_DELETED);
    }

    [Fact]
    public async Task RequestTakenOverByAnotherReplica_ThisRoundDoesNotDelete()
    {
        await RequestAsync(s_person);
        MakeDue(s_person);
        // Пока эта реплика проверяет, аренда истекла и запрос взяла другая (номер взятия вырос): первая ничего не делает.
        _keycloak.OnClientsRead = async () =>
        {
            _factory.AccountDeletions.ExpireLease(s_person.Id);
            await _factory.AccountDeletions.ClaimDueAsync(10, TimeSpan.FromMinutes(5), DateTimeOffset.UtcNow, default);
        };

        await RunAsync();

        Assert.Empty(_keycloak.DeletedUsers);
        Assert.Equal(AccountDeletionStatus.Pending, Assert.Single(_factory.AccountDeletions.Items).Status);
    }

    [Fact]
    public async Task TwoLastAdminsOnTwoReplicas_AtMostOneDeleted_TheOtherIsBlockedOnNextRound()
    {
        _keycloak.Add(s_secondAdmin, [AuthModes.ADMIN]);
        await RequestAsync(s_admin);
        await RequestAsync(s_secondAdmin); // оба запроса приняты: каждый видит в другом «не последнего админа»
        MakeDue(s_admin);
        MakeDue(s_secondAdmin);
        _keycloak.DeleteDelay = TimeSpan.FromMilliseconds(300);
        AccountDeletionOptions options = _factory.Services.GetRequiredService<IOptions<AccountDeletionOptions>>().Value;
        options.BatchSize = 1; // каждая «реплика» берёт по одному запросу
        try
        {
            await Task.WhenAll(RunAsync(), RunAsync());

            Assert.Single(_keycloak.DeletedUsers); // без блокировки удалились бы оба

            _keycloak.DeleteDelay = TimeSpan.Zero;
            await RunAsync();
        }
        finally
        {
            options.BatchSize = 20;
        }

        Assert.Single(_keycloak.DeletedUsers);
        Assert.Equal(
            [AccountDeletionStatus.Completed, AccountDeletionStatus.Blocked],
            _factory.AccountDeletions.Items.Select(item => item.Status).Order());
    }

    [Fact]
    public async Task Deletion_AnonymizesPhoneAndEmailChangeEventsInOutbox_OfThisUserOnly()
    {
        EventSubscription subscription = await SubscribeAsync();
        Guid other = Guid.NewGuid();
        string Payload(Guid id) => $$$"""{"type":"user.phone_changed","userId":"{{{id}}}","data":{"old":"+79990000111","new":"+79990000777"}}""";
        _factory.Outbox.Add(new OutboxEvent("user.phone_changed", $"{subscription.Id:N}:{s_person.Id:N}", Payload(s_person.Id)));
        _factory.Outbox.Add(new OutboxEvent("user.email_changed", $"{subscription.Id:N}:{s_person.Id:N}", Payload(s_person.Id)));
        _factory.Outbox.Add(new OutboxEvent("user.phone_changed", $"{subscription.Id:N}:{other:N}", Payload(other)));
        await RequestAsync(s_person);
        MakeDue(s_person);

        await RunAsync();

        IReadOnlyList<OutboxEvent> items = _factory.Outbox.Items;
        Assert.All(items.Where(item => item.Key.EndsWith($":{s_person.Id:N}", StringComparison.Ordinal)), item =>
        {
            using JsonDocument json = JsonDocument.Parse(item.PayloadJson);
            Assert.Equal("{}", json.RootElement.GetProperty("data").GetRawText());
            AssertNoPersonalData(item.PayloadJson);
        });
        Assert.Contains("+79990000777", items.Single(item => item.Key.EndsWith($":{other:N}", StringComparison.Ordinal)).PayloadJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FailingRequests_BackOff_DoNotDisplaceOthers()
    {
        // Три человека; пачка — один запрос. Падающий (Keycloak не удаляет) уходит на паузу и не мешает остальным.
        TestUser second = new("второй", Guid.NewGuid(), "+79990000888", [AuthModes.CUSTOMER], AuthModes.CUSTOMER);
        _keycloak.Add(second, []);
        await RequestAsync(s_person);
        await RequestAsync(second);
        MakeDue(s_person);
        _factory.AccountDeletions.SetScheduledAt(second.Id, DateTimeOffset.UtcNow.AddSeconds(-30)); // s_person — раньше
        AccountDeletionOptions options = _factory.Services.GetRequiredService<IOptions<AccountDeletionOptions>>().Value;
        options.BatchSize = 1;
        try
        {
            _keycloak.DeleteUnavailable = true;
            await RunAsync(); // берётся первый (самый старый), падает, уходит на паузу
            AccountDeletionRequest failing = _factory.AccountDeletions.Items.Single(item => item.UserId == s_person.Id);
            Assert.Equal(1, failing.Attempts);
            Assert.InRange(failing.NextAttemptAt!.Value - DateTimeOffset.UtcNow, TimeSpan.FromSeconds(50), TimeSpan.FromSeconds(61));

            _keycloak.DeleteUnavailable = false;
            await RunAsync(); // первый ждёт паузы — берётся второй
        }
        finally
        {
            options.BatchSize = 20;
        }

        Assert.Equal([second.Id], _keycloak.DeletedUsers);
        Assert.Equal(AccountDeletionStatus.Pending, _factory.AccountDeletions.Items.Single(item => item.UserId == s_person.Id).Status);
    }

    [Theory]
    [InlineData(1, 60)]
    [InlineData(2, 120)]
    [InlineData(3, 240)]
    [InlineData(6, 1920)]
    [InlineData(7, 3600)]
    [InlineData(50, 3600)]
    [InlineData(0, 60)]
    public void RetryDelay_GrowsFromOneMinuteToOneHour(int attempts, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), AccountDeletionProcessor.RetryDelay(attempts));

    // ───────────────────────────── помощники ─────────────────────────────

    private static AuditEntry Entry(string action, Guid objectId, string objectName, string changes, Guid actorId, string actorName) =>
        AuditEntry.Create(DateTimeOffset.UtcNow, action, AuditActions.USER_OBJECT, objectId, objectName, changes, actorId, actorName, null, null);

    private void MakeDue(TestUser user) => _factory.AccountDeletions.SetScheduledAt(user.Id, DateTimeOffset.UtcNow.AddMinutes(-1));

    private async Task<EventSubscription> SubscribeAsync()
    {
        EventSubscription subscription = EventSubscription.Create("Профили", "https://hooks.example.test/e", [], null, "protected", DateTimeOffset.UtcNow, null);
        await _factory.Subscriptions.AddAsync(subscription, default);
        return subscription;
    }

    // Один «экземпляр сервиса» — свой круг в своей области.
    private async Task<int> RunAsync()
    {
        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AccountDeletionProcessor>().ProcessDueAsync(default);
    }

    private KeycloakEventsPoller CreatePoller() =>
        new(
            _factory.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new EventsOptions { KeycloakPollSeconds = 15 }),
            TimeProvider.System,
            NullLogger<KeycloakEventsPoller>.Instance);

    private static void AssertNoPersonalData(string text)
    {
        foreach (string secret in new[] { "79990000777", EMAIL, s_person.Phone })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }
    }

    private async Task<HttpResponseMessage> GetAsync(TestUser user)
    {
        using HttpClient client = _factory.CreateClientFor(user);
        return await client.GetAsync(new Uri(URL, UriKind.Relative));
    }

    private async Task<HttpResponseMessage> RequestAsync(TestUser user, bool? confirmed = true, TimeSpan? loggedInAgo = null)
    {
        using HttpClient client = _factory.CreateClientFor(user, DateTimeOffset.UtcNow - (loggedInAgo ?? TimeSpan.Zero));
        return await client.PostAsJsonAsync(URL, new { confirmed });
    }

    private async Task<HttpResponseMessage> CancelAsync(TestUser user)
    {
        using HttpClient client = _factory.CreateClientFor(user);
        return await client.DeleteAsync(new Uri(URL, UriKind.Relative));
    }

    private static async Task<JsonElement> ResultAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("result").Clone();
    }

    private static async Task<JsonElement> ErrorAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("error").GetProperty("messages")[0].Clone();
    }

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await ErrorAsync(response)).GetProperty("code").GetString());
    }
}
