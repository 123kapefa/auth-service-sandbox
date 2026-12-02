using AuthService.Core.Abstractions;
using AuthService.Domain.AccountDeletion;
using AuthService.Domain.AuditLog;
using AuthService.Domain.Invitations;
using AuthService.Domain.Sessions;
using AuthService.InfrastructureTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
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
            ["attempts", "blocked_apps", "finished_at", "id", "locked_until", "next_attempt_at", "requested_at", "scheduled_at", "started_at", "status", "user_id"],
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
        await InScopeAsync<IAccountDeletionStore>(store => store.ReleaseAsync(claimed.Id, claimed.Attempts, null, CancellationToken.None));
        Assert.Equal(AccountDeletionCancelResult.Cancelled, await CancelAsync(user, Now + s_grace + TimeSpan.FromMinutes(3)));
        Assert.Equal(AccountDeletionCancelResult.NotPending, await CancelAsync(user, Now + s_grace + TimeSpan.FromMinutes(4)));
    }

    [Fact]
    public async Task Release_WithRetryAt_WaitsUntilThen_AndOnlyForTheOwner()
    {
        Guid failing = Guid.CreateVersion7();
        Guid healthy = Guid.CreateVersion7();
        await AddAsync(AccountDeletionRequest.Create(failing, Now, s_grace));
        await AddAsync(AccountDeletionRequest.Create(healthy, Now.AddMinutes(1), s_grace));
        DateTimeOffset round = Now + s_grace + TimeSpan.FromMinutes(5);
        AccountDeletionRequest first = Assert.Single(await ClaimAsync(round, batch: 1));
        Assert.Equal((failing, 1), (first.UserId, first.Attempts));

        await InScopeAsync<IAccountDeletionStore>(store => store.ReleaseAsync(first.Id, first.Attempts + 5, round.AddHours(1), CancellationToken.None)); // чужой номер — не применяется
        Assert.Equal(AccountDeletionCancelResult.InProgress, await CancelAsync(failing, round.AddSeconds(1))); // всё ещё держит первый: чужое освобождение не применилось
        await InScopeAsync<IAccountDeletionStore>(store => store.ReleaseAsync(first.Id, first.Attempts, round.AddMinutes(10), CancellationToken.None));

        // Падающий запрос ждёт паузы и не вытесняет остальные: при пачке в один берётся здоровый.
        Assert.Equal([healthy], (await ClaimAsync(round.AddMinutes(1), batch: 1)).Select(request => request.UserId));
        Assert.Equal([failing], (await ClaimAsync(round.AddMinutes(11), batch: 1)).Select(request => request.UserId));
        AccountDeletionRequest again = (await InScopeAsync<IAccountDeletionStore, AccountDeletionRequest?>(store => store.FindPendingAsync(failing, CancellationToken.None)))!;
        Assert.Equal(2, again.Attempts);
    }

    [Fact]
    public async Task ExtendLease_OnlyOwnerOfPendingRequest_FalseAfterCancelOrTakeover()
    {
        Guid user = Guid.CreateVersion7();
        await AddAsync(AccountDeletionRequest.Create(user, Now, s_grace));
        DateTimeOffset round = Now + s_grace + TimeSpan.FromMinutes(1);
        AccountDeletionRequest claimed = Assert.Single(await ClaimAsync(round));

        Assert.True(await ExtendAsync(claimed, round.AddMinutes(10)));
        Assert.Equal(AccountDeletionCancelResult.InProgress, await CancelAsync(user, round.AddMinutes(8))); // продлённая аренда держит отмену
        Assert.False(await InScopeAsync<IAccountDeletionStore, bool>(store => store.TryExtendLeaseAsync(claimed.Id, claimed.Attempts + 1, round.AddHours(1), CancellationToken.None)));

        // Аренда истекла (упавший экземпляр), запрос взял другой: у первого продление не проходит.
        AccountDeletionRequest second = Assert.Single(await ClaimAsync(round.AddMinutes(11)));
        Assert.Equal(claimed.Attempts + 1, second.Attempts);
        Assert.False(await ExtendAsync(claimed, round.AddHours(1)));
        Assert.True(await ExtendAsync(second, round.AddHours(1)));

        await InScopeAsync<IAccountDeletionStore>(store => store.ReleaseAsync(second.Id, second.Attempts, null, CancellationToken.None));
        Assert.Equal(AccountDeletionCancelResult.Cancelled, await CancelAsync(user, round.AddMinutes(12)));
        Assert.False(await ExtendAsync(second, round.AddHours(2))); // отменён — продлевать нечего
        Assert.False(await BeginAsync(second, round.AddHours(2), round.AddMinutes(13))); // и начинать удаление нельзя
    }

    [Fact]
    public async Task BeginDeletion_IsPointOfNoReturn_CancelRefusedEvenAfterLeaseExpires()
    {
        Guid user = Guid.CreateVersion7();
        await AddAsync(AccountDeletionRequest.Create(user, Now, s_grace));
        DateTimeOffset round = Now + s_grace + TimeSpan.FromMinutes(1);
        AccountDeletionRequest claimed = Assert.Single(await ClaimAsync(round));

        Assert.True(await BeginAsync(claimed, round + s_lease, round.AddSeconds(30)));

        AccountDeletionRequest started = (await InScopeAsync<IAccountDeletionStore, AccountDeletionRequest?>(store => store.FindPendingAsync(user, CancellationToken.None)))!;
        Assert.Equal(round.AddSeconds(30), started.StartedAt);
        Assert.Equal(AccountDeletionCancelResult.InProgress, await CancelAsync(user, round + s_lease + TimeSpan.FromHours(1))); // аренда давно истекла, но удаление начато
        Assert.Single(await ClaimAsync(round + s_lease + TimeSpan.FromHours(1))); // и его заканчивает другая реплика
        Assert.True(await InScopeAsync<IAccountDeletionStore, bool>(store => store.TryCompleteAsync(claimed.Id, round.AddHours(2), CancellationToken.None)));
    }

    [Fact]
    public async Task Cancel_WinsOverBegin_WhenBothRace_ExactlyOneOfThemSucceeds()
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            Guid user = Guid.CreateVersion7();
            await AddAsync(AccountDeletionRequest.Create(user, Now, s_grace));
            DateTimeOffset round = Now + s_grace + TimeSpan.FromMinutes(1);
            AccountDeletionRequest claimed = Assert.Single(await ClaimAsync(round));
            // Аренда уже истекла к моменту отмены (долгая проверка админа), а вторая реплика ещё не перехватила.
            Task<AccountDeletionCancelResult> cancel = CancelAsync(user, round + s_lease + TimeSpan.FromMinutes(1));
            Task<bool> begin = BeginAsync(claimed, round + s_lease + TimeSpan.FromMinutes(10), round + s_lease + TimeSpan.FromMinutes(1));

            await Task.WhenAll(cancel, begin);

            Assert.True((await cancel == AccountDeletionCancelResult.Cancelled) != await begin, "ровно одно из двух: отмена или начало удаления");
            await InScopeAsync<IAccountDeletionStore, bool>(store => store.TryCompleteAsync(claimed.Id, round, CancellationToken.None));
        }
    }

    [Fact]
    public async Task AdminDeletionLock_OneHolderAtATime_ReleasedOnDispose()
    {
        await using AsyncServiceScope first = Fixture.Services.CreateAsyncScope();
        await using AsyncServiceScope second = Fixture.Services.CreateAsyncScope();
        IAccountDeletionStore storeA = first.ServiceProvider.GetRequiredService<IAccountDeletionStore>();
        IAccountDeletionStore storeB = second.ServiceProvider.GetRequiredService<IAccountDeletionStore>();

        IAsyncDisposable? held = await storeA.TryLockAdminDeletionAsync(CancellationToken.None);
        Assert.NotNull(held);
        Assert.Null(await storeB.TryLockAdminDeletionAsync(CancellationToken.None)); // вторая реплика ждёт круга
        await held.DisposeAsync();

        IAsyncDisposable? next = await storeB.TryLockAdminDeletionAsync(CancellationToken.None);
        Assert.NotNull(next);
        Assert.Null(await storeA.TryLockAdminDeletionAsync(CancellationToken.None));
        await next.DisposeAsync();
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
        await InScopeAsync<ILoginDeviceStore, bool>(store => store.RecordAsync(LoginDevice.Record("s-1", user, "Mozilla", Now), CancellationToken.None));
        await InScopeAsync<ILoginDeviceStore, bool>(store => store.RecordAsync(LoginDevice.Record("s-2", other, "Mozilla", Now), CancellationToken.None));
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

    private Task<bool> ExtendAsync(AccountDeletionRequest request, DateTimeOffset until) =>
        InScopeAsync<IAccountDeletionStore, bool>(store => store.TryExtendLeaseAsync(request.Id, request.Attempts, until, CancellationToken.None));

    private Task<bool> BeginAsync(AccountDeletionRequest request, DateTimeOffset until, DateTimeOffset now) =>
        InScopeAsync<IAccountDeletionStore, bool>(store => store.TryBeginDeletionAsync(request.Id, request.Attempts, until, now, CancellationToken.None));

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
