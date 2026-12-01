using AuthService.Core.Abstractions;
using AuthService.Domain.AccountDeletion;
using AuthService.Domain.AuditLog;
using AuthService.Domain.Invitations;
using AuthService.Domain.Sessions;
using AuthService.InfrastructureTests.Infrastructure;
using Npgsql;
using Xunit;

namespace AuthService.InfrastructureTests;

/// <summary>
/// Запросы на удаление аккаунта (15.3) на настоящем Postgres: один ожидающий запрос на человека, взятие в работу без дублей между экземплярами сервиса
/// (<c>FOR UPDATE SKIP LOCKED</c> с арендой), отмена не проходит, пока запрос удаляется, и очистка данных человека в журнале, приглашениях и устройствах.
/// </summary>
[Collection(InfrastructureCollection.NAME)]
[Trait("Category", TestCategories.INFRASTRUCTURE)]
public sealed class AccountDeletionStoreTests(InfrastructureFixture fixture) : PostgresTest(fixture)
{
    private static readonly TimeSpan s_grace = TimeSpan.FromDays(14);
    private static readonly TimeSpan s_lease = TimeSpan.FromMinutes(5);

    [Fact]
    public async Task AddFind_RoundTrips_AndNoPersonalDataColumns()
    {
        Guid user = Guid.CreateVersion7();
        AccountDeletionRequest request = AccountDeletionRequest.Create(user, Now, s_grace);

        Assert.True(await AddAsync(request));

        AccountDeletionRequest found = (await InScopeAsync<IAccountDeletionStore, AccountDeletionRequest?>(store => store.FindPendingAsync(user, CancellationToken.None)))!;
        Assert.Equal((request.Id, AccountDeletionStatus.Pending, Now + s_grace), (found.Id, found.Status, found.ScheduledAt));
        Assert.Empty(found.BlockedApps);
        Assert.Equal(
            ["blocked_apps", "finished_at", "id", "locked_until", "requested_at", "scheduled_at", "status", "user_id"],
            await ColumnsAsync());
    }

    [Fact]
    public async Task OnePendingPerPerson_SecondAddFalse_ButAllowedAfterCancel()
    {
        Guid user = Guid.CreateVersion7();
        Assert.True(await AddAsync(AccountDeletionRequest.Create(user, Now, s_grace)));

        Assert.False(await AddAsync(AccountDeletionRequest.Create(user, Now.AddMinutes(1), s_grace)));
        Assert.Equal(AccountDeletionCancelResult.Cancelled, await CancelAsync(user, Now.AddMinutes(2)));
        Assert.True(await AddAsync(AccountDeletionRequest.Create(user, Now.AddMinutes(3), s_grace)));

        AccountDeletionRequest latest = (await InScopeAsync<IAccountDeletionStore, AccountDeletionRequest?>(store => store.FindLatestAsync(user, CancellationToken.None)))!;
        Assert.Equal((AccountDeletionStatus.Pending, Now.AddMinutes(3)), (latest.Status, latest.RequestedAt));
    }

    [Fact]
    public async Task Add_TwentyAtOnce_ExactlyOneWins()
    {
        Guid user = Guid.CreateVersion7();

        bool[] results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => AddAsync(AccountDeletionRequest.Create(user, Now, s_grace))));

        Assert.Equal(1, results.Count(result => result));
    }

    [Fact]
    public async Task Claim_OnlyDue_AndOnlyOnceUntilLeaseEnds_ThenAnotherInstanceTakesOver()
    {
        Guid due = Guid.CreateVersion7();
        Guid later = Guid.CreateVersion7();
        await AddAsync(AccountDeletionRequest.Create(due, Now, s_grace));
        await AddAsync(AccountDeletionRequest.Create(later, Now.AddDays(1), s_grace));
        DateTimeOffset deadline = Now + s_grace;

        Assert.Empty(await ClaimAsync(deadline.AddMinutes(-1)));
        Assert.Equal([due], (await ClaimAsync(deadline.AddMinutes(1))).Select(request => request.UserId));
        Assert.Empty(await ClaimAsync(deadline.AddMinutes(2))); // держит первый экземпляр
        Assert.Equal([due], (await ClaimAsync(deadline.AddMinutes(1) + s_lease + TimeSpan.FromSeconds(1))).Select(request => request.UserId)); // аренда истекла — упавший экземпляр не держит
    }

    [Fact]
    public async Task Claim_ManyInstancesAtOnce_EachRequestTakenByExactlyOne()
    {
        Guid[] users = [.. Enumerable.Range(0, 12).Select(_ => Guid.CreateVersion7())];
        foreach (Guid user in users)
        {
            await AddAsync(AccountDeletionRequest.Create(user, Now, s_grace));
        }

        IReadOnlyList<AccountDeletionRequest>[] taken = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => ClaimAsync(Now + s_grace + TimeSpan.FromMinutes(1), batch: 4)));

        Guid[] all = [.. taken.SelectMany(batch => batch).Select(request => request.UserId)];
        Assert.Equal(users.Length, all.Length);
        Assert.Equal(users.Order(), all.Order());
    }

    [Fact]
    public async Task Cancel_RequestBeingDeleted_Refused_UntilReleased()
    {
        Guid user = Guid.CreateVersion7();
        await AddAsync(AccountDeletionRequest.Create(user, Now, s_grace));
        AccountDeletionRequest claimed = Assert.Single(await ClaimAsync(Now + s_grace + TimeSpan.FromMinutes(1)));

        Assert.Equal(AccountDeletionCancelResult.InProgress, await CancelAsync(user, Now + s_grace + TimeSpan.FromMinutes(2)));
        await InScopeAsync<IAccountDeletionStore>(store => store.ReleaseAsync(claimed.Id, CancellationToken.None));
        Assert.Equal(AccountDeletionCancelResult.Cancelled, await CancelAsync(user, Now + s_grace + TimeSpan.FromMinutes(3)));
        Assert.Equal(AccountDeletionCancelResult.NotPending, await CancelAsync(user, Now + s_grace + TimeSpan.FromMinutes(4)));
    }

    [Fact]
    public async Task CompleteAndBlock_OnlyFromPending_OnlyOnce()
    {
        Guid user = Guid.CreateVersion7();
        Guid blocked = Guid.CreateVersion7();
        AccountDeletionRequest request = AccountDeletionRequest.Create(user, Now, s_grace);
        AccountDeletionRequest toBlock = AccountDeletionRequest.Create(blocked, Now, s_grace);
        await AddAsync(request);
        await AddAsync(toBlock);

        bool[] completed = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => InScopeAsync<IAccountDeletionStore, bool>(store => store.TryCompleteAsync(request.Id, Now, CancellationToken.None))));
        Assert.Equal(1, completed.Count(result => result));
        Assert.False(await InScopeAsync<IAccountDeletionStore, bool>(store => store.TryBlockAsync(request.Id, ["app"], Now, CancellationToken.None)));

        Assert.True(await InScopeAsync<IAccountDeletionStore, bool>(store => store.TryBlockAsync(toBlock.Id, ["app-1", "app-2"], Now, CancellationToken.None)));
        AccountDeletionRequest stored = (await InScopeAsync<IAccountDeletionStore, AccountDeletionRequest?>(store => store.FindLatestAsync(blocked, CancellationToken.None)))!;
        Assert.Equal(AccountDeletionStatus.Blocked, stored.Status);
        Assert.Equal(["app-1", "app-2"], stored.BlockedApps);
        Assert.Null(await InScopeAsync<IAccountDeletionStore, AccountDeletionRequest?>(store => store.FindPendingAsync(blocked, CancellationToken.None)));
        Assert.Empty(await ClaimAsync(Now + s_grace + TimeSpan.FromDays(1))); // остановленный и выполненный не берутся
    }

    [Fact]
    public async Task EraseData_RemovesInvitationsDevicesAndNamesInJournal_KeepsOthers()
    {
        Guid user = Guid.CreateVersion7();
        Guid other = Guid.CreateVersion7();
        Invitation toHim = Invitation.Create(Now, "manager-1c", ["operator"], InvitationChannel.Phone, "79990000001", Invitation.Hash("a"), TimeSpan.FromDays(7), other, "Админ");
        Invitation acceptedByHim = Invitation.Create(Now, "manager-1c", ["operator"], InvitationChannel.Email, "his@example.com", Invitation.Hash("b"), TimeSpan.FromDays(7), other, "Админ");
        Invitation byHim = Invitation.Create(Now, "manager-1c", ["operator"], InvitationChannel.Email, "third@example.com", Invitation.Hash("c"), TimeSpan.FromDays(7), user, "+79990000001");
        Invitation unrelated = Invitation.Create(Now, "manager-1c", ["operator"], InvitationChannel.Email, "x@example.com", Invitation.Hash("d"), TimeSpan.FromDays(7), other, "Админ");
        foreach (Invitation invitation in new[] { toHim, acceptedByHim, byHim, unrelated })
        {
            await InScopeAsync<IInvitationStore, bool>(store => store.AddAsync(invitation, CancellationToken.None));
        }

        await InScopeAsync<IInvitationStore, bool>(store => store.TryAcceptAsync(acceptedByHim.Id, user, Now, CancellationToken.None));
        await InScopeAsync<ILoginDeviceStore>(store => store.RecordAsync(LoginDevice.Record("s-1", user, "Mozilla", Now), CancellationToken.None));
        await InScopeAsync<ILoginDeviceStore>(store => store.RecordAsync(LoginDevice.Record("s-2", other, "Mozilla", Now), CancellationToken.None));
        await InScopeAsync<IAuditLog>(log => log.RecordAsync(Entry(AuditActions.USER_PHONE_CHANGED, user, "79990000001", "{\"new\":\"+79990000001\"}", user, "+79990000001"), CancellationToken.None));
        await InScopeAsync<IAuditLog>(log => log.RecordAsync(Entry(AuditActions.INVITATION_CREATED, toHim.Id, "79990000001", "{\"app\":\"manager-1c\"}", other, "Админ"), CancellationToken.None));
        await InScopeAsync<IAuditLog>(log => log.RecordAsync(Entry(AuditActions.USER_RESTRICTION_CHANGED, other, "79990000002", "{}", user, "+79990000001"), CancellationToken.None));
        await InScopeAsync<IAuditLog>(log => log.RecordAsync(Entry(AuditActions.INVITATION_CREATED, unrelated.Id, "x@example.com", "{}", other, "Админ"), CancellationToken.None));

        IReadOnlyList<Guid> erased = await InScopeAsync<IInvitationStore, IReadOnlyList<Guid>>(store => store.EraseForPersonAsync(user, ["79990000001"], CancellationToken.None));
        Assert.Equal(new[] { toHim.Id, acceptedByHim.Id }.Order(), erased.Order());
        Assert.Equal(1, await InScopeAsync<ILoginDeviceStore, int>(store => store.DeleteForUserAsync(user, CancellationToken.None)));
        await InScopeAsync<IAuditLog>(log => log.EraseUserAsync(user, erased, CancellationToken.None));

        Assert.Equal(["third@example.com", "x@example.com"], (await InScopeAsync<IInvitationStore, IReadOnlyList<Invitation>>(store => store.ListAsync("manager-1c", 10, CancellationToken.None))).Select(item => item.Address).Order().ToArray());
        Assert.Null((await InScopeAsync<IInvitationStore, Invitation?>(store => store.FindAsync(byHim.Id, CancellationToken.None)))!.InvitedByName);
        Assert.Equal("Админ", (await InScopeAsync<IInvitationStore, Invitation?>(store => store.FindAsync(unrelated.Id, CancellationToken.None)))!.InvitedByName);
        AuditPage journal = await InScopeAsync<IAuditLog, AuditPage>(log => log.SearchAsync(new AuditQuery(null, null, null, null, null, 1, 50), CancellationToken.None));
        AuditEntry phone = journal.Items.Single(item => item.Action == AuditActions.USER_PHONE_CHANGED);
        Assert.Equal(("{}", null, null), (phone.Changes, phone.ObjectName, phone.ActorName));
        Assert.Null(journal.Items.Single(item => item.ObjectId == toHim.Id).ObjectName);
        AuditEntry done = journal.Items.Single(item => item.Action == AuditActions.USER_RESTRICTION_CHANGED);
        Assert.Equal(("79990000002", null), (done.ObjectName, done.ActorName)); // чужой объект остался, а его имя как исполнителя стёрто
        Assert.Equal("x@example.com", journal.Items.Single(item => item.ObjectId == unrelated.Id).ObjectName);
        Assert.Equal("Админ", journal.Items.Single(item => item.ObjectId == unrelated.Id).ActorName);
    }

    private static AuditEntry Entry(string action, Guid objectId, string objectName, string changes, Guid actorId, string actorName) =>
        AuditEntry.Create(Now, action, AuditActions.USER_OBJECT, objectId, objectName, changes, actorId, actorName, null, null);

    private Task<bool> AddAsync(AccountDeletionRequest request) =>
        InScopeAsync<IAccountDeletionStore, bool>(store => store.AddAsync(request, CancellationToken.None));

    private Task<AccountDeletionCancelResult> CancelAsync(Guid user, DateTimeOffset now) =>
        InScopeAsync<IAccountDeletionStore, AccountDeletionCancelResult>(store => store.TryCancelAsync(user, now, CancellationToken.None));

    private Task<IReadOnlyList<AccountDeletionRequest>> ClaimAsync(DateTimeOffset now, int batch = 50) =>
        InScopeAsync<IAccountDeletionStore, IReadOnlyList<AccountDeletionRequest>>(store => store.ClaimDueAsync(batch, s_lease, now, CancellationToken.None));

    private async Task<string[]> ColumnsAsync()
    {
        await using NpgsqlConnection connection = await Fixture.OpenDatabaseAsync();
        await using var command = new NpgsqlCommand(
            "select column_name from information_schema.columns where table_schema = 'auth' and table_name = 'account_deletion_requests' order by column_name", connection);
        List<string> columns = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            columns.Add(reader.GetString(0));
        }

        return [.. columns];
    }
}
