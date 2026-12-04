using AuthService.Core.Abstractions;
using AuthService.Domain.AccountDeletion;
using AuthService.Domain.AuditLog;
using AuthService.Domain.Invitations;
using AuthService.Domain.Sessions;
using AuthService.InfrastructureTests.Infrastructure;
using Xunit;

namespace AuthService.InfrastructureTests;

/// <summary>
/// Срок хранения (15.4) на настоящем Postgres: удаление устаревшего пачками по видам данных — журнал действий, устройства входа, приглашения в конечных статусах,
/// запросы на удаление аккаунта. Свежее, ожидающее и не вышедшее по сроку не удаляется; пачка ограничивает число удалённых строк за запрос.
/// </summary>
[Collection(InfrastructureCollection.NAME)]
[Trait("Category", TestCategories.INFRASTRUCTURE)]
public sealed class RetentionStoreTests(InfrastructureFixture fixture) : PostgresTest(fixture)
{
    private static readonly Guid s_user = Guid.CreateVersion7();

    [Fact]
    public async Task Audit_PurgesOnlyOlderThanCutoff_OldestFirst_InBatches()
    {
        DateTimeOffset cutoff = Now.AddDays(-365);
        foreach (int days in new[] { 400, 399, 398, 366, 364, 1 })
        {
            await InScopeAsync<IAuditLog>(log => log.RecordAsync(AuditEntry.Create(Now.AddDays(-days), "user.blocked", "user", s_user, null, "{}", null, null, null, null), CancellationToken.None));
        }

        Assert.Equal(2, await PurgeAuditAsync(cutoff, 2)); // пачка: два самых старых
        Assert.Equal(6 - 2, (await AuditCountAsync()));
        Assert.Equal(2, await PurgeAuditAsync(cutoff, 2)); // остальные устаревшие
        Assert.Equal(0, await PurgeAuditAsync(cutoff, 2)); // больше нечего
        AuditPage left = await InScopeAsync<IAuditLog, AuditPage>(log => log.SearchAsync(new AuditQuery(null, null, null, null, null, 1, 50), CancellationToken.None));
        Assert.Equal([Now.AddDays(-1), Now.AddDays(-364)], left.Items.Select(entry => entry.OccurredAt));
    }

    [Fact]
    public async Task LoginDevices_PurgesOnlyOlderThanCutoff()
    {
        foreach ((string session, int days) in new[] { ("a", 200), ("b", 181), ("c", 179), ("d", 1) })
        {
            await InScopeAsync<ILoginDeviceStore, bool>(store => store.RecordAsync(LoginDevice.Record(session, s_user, "Firefox", Now.AddDays(-days)), CancellationToken.None));
        }

        Assert.Equal(1, await InScopeAsync<ILoginDeviceStore, int>(store => store.PurgeAsync(Now.AddDays(-180), 1, CancellationToken.None))); // пачка из одного
        Assert.Equal(1, await InScopeAsync<ILoginDeviceStore, int>(store => store.PurgeAsync(Now.AddDays(-180), 1000, CancellationToken.None)));

        IReadOnlyDictionary<string, string?> left = await InScopeAsync<ILoginDeviceStore, IReadOnlyDictionary<string, string?>>(
            store => store.GetUserAgentsAsync(s_user, ["a", "b", "c", "d"], CancellationToken.None));
        Assert.Equal(["c", "d"], left.Keys.Order());
    }

    [Fact]
    public async Task Invitations_PurgesFinishedByTheirOwnMoment_NeverWaitingOnes()
    {
        DateTimeOffset cutoff = Now.AddDays(-90);
        Guid acceptedOld = await InvitationAsync("accepted-old@example.com", Now.AddDays(-100), accept: Now.AddDays(-95));
        Guid acceptedFresh = await InvitationAsync("accepted-fresh@example.com", Now.AddDays(-100), accept: Now.AddDays(-5), lifetime: TimeSpan.FromDays(365)); // создано давно, принято недавно
        Guid revokedOld = await InvitationAsync("revoked-old@example.com", Now.AddDays(-100), revoke: Now.AddDays(-92));
        Guid revokedFresh = await InvitationAsync("revoked-fresh@example.com", Now.AddDays(-100), revoke: Now.AddDays(-2));
        Guid expiredOld = await InvitationAsync("expired-old@example.com", Now.AddDays(-100), expire: true); // срок ссылки вышел 93 дня назад, статус записан
        Guid forgotten = await InvitationAsync("forgotten@example.com", Now.AddDays(-100)); // ссылка просрочена, никто не открывал: статус всё ещё Pending
        Guid expiredFresh = await InvitationAsync("expired-fresh@example.com", Now.AddDays(-10)); // просрочена 3 дня назад
        Guid waiting = await InvitationAsync("waiting@example.com", Now.AddDays(-100), lifetime: TimeSpan.FromDays(365)); // создано давно, ссылка действует
        Guid pending = await InvitationAsync("pending@example.com", Now);

        Assert.Equal(2, await InScopeAsync<IInvitationStore, int>(store => store.PurgeFinishedAsync(cutoff, 2, CancellationToken.None)));
        Assert.Equal(2, await InScopeAsync<IInvitationStore, int>(store => store.PurgeFinishedAsync(cutoff, 1000, CancellationToken.None))); // остальные два
        Assert.Equal(0, await InScopeAsync<IInvitationStore, int>(store => store.PurgeFinishedAsync(cutoff, 1000, CancellationToken.None)));

        IReadOnlyList<Invitation> left = await InScopeAsync<IInvitationStore, IReadOnlyList<Invitation>>(store => store.ListAsync("manager-1c", 100, CancellationToken.None));
        Assert.Equal(
            new HashSet<Guid> { acceptedFresh, revokedFresh, expiredFresh, waiting, pending },
            left.Select(item => item.Id).ToHashSet());
        Assert.DoesNotContain(left, item => item.Id == acceptedOld || item.Id == revokedOld || item.Id == expiredOld || item.Id == forgotten);
    }

    [Fact]
    public async Task AccountDeletions_FinishedByTheirTerms_NeverPending()
    {
        DateTimeOffset finished = Now.AddDays(-90);
        DateTimeOffset blocked = Now.AddDays(-180);
        Guid completedOld = await DeletionAsync(Now.AddDays(-110), DeletionEnd.Complete, Now.AddDays(-100));
        Guid completedFresh = await DeletionAsync(Now.AddDays(-110), DeletionEnd.Complete, Now.AddDays(-10)); // просили давно, завершён недавно
        Guid cancelledOld = await DeletionAsync(Now.AddDays(-110), DeletionEnd.Cancel, Now.AddDays(-100));
        Guid blockedMiddle = await DeletionAsync(Now.AddDays(-150), DeletionEnd.Block, Now.AddDays(-120)); // остановленные хранятся дольше
        Guid blockedOld = await DeletionAsync(Now.AddDays(-250), DeletionEnd.Block, Now.AddDays(-200));
        Guid pendingOld = await DeletionAsync(Now.AddDays(-500), DeletionEnd.None, null); // ожидает (например, обработчик выключен) — не трогаем

        Assert.Equal(2, await InScopeAsync<IAccountDeletionStore, int>(store => store.PurgeFinishedAsync(finished, blocked, 2, CancellationToken.None)));
        Assert.Equal(1, await InScopeAsync<IAccountDeletionStore, int>(store => store.PurgeFinishedAsync(finished, blocked, 1000, CancellationToken.None)));
        Assert.Equal(0, await InScopeAsync<IAccountDeletionStore, int>(store => store.PurgeFinishedAsync(finished, blocked, 1000, CancellationToken.None)));

        Assert.Equal(
            new HashSet<Guid> { completedFresh, blockedMiddle, pendingOld },
            (await RequestIdsAsync()).ToHashSet());
        Assert.DoesNotContain(await RequestIdsAsync(), id => id == completedOld || id == cancelledOld || id == blockedOld);
    }

    [Fact]
    public async Task AccountDeletions_DisabledBoundary_NothingOfThatKindIsDeleted()
    {
        await DeletionAsync(Now.AddDays(-3000), DeletionEnd.Complete, Now.AddDays(-2900));
        await DeletionAsync(Now.AddDays(-3000), DeletionEnd.Block, Now.AddDays(-2900));

        // Граница «с начала времён» (срок выключен) ничего не захватывает.
        Assert.Equal(0, await InScopeAsync<IAccountDeletionStore, int>(
            store => store.PurgeFinishedAsync(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 1000, CancellationToken.None)));
        Assert.Equal(1, await InScopeAsync<IAccountDeletionStore, int>(
            store => store.PurgeFinishedAsync(DateTimeOffset.UnixEpoch, Now, 1000, CancellationToken.None))); // только остановленные
        Assert.Single(await RequestIdsAsync());
    }

    private enum DeletionEnd
    {
        None,
        Complete,
        Cancel,
        Block,
    }

    private Task<int> PurgeAuditAsync(DateTimeOffset before, int batch) =>
        InScopeAsync<IAuditLog, int>(log => log.PurgeAsync(before, batch, CancellationToken.None));

    private async Task<int> AuditCountAsync() =>
        (await InScopeAsync<IAuditLog, AuditPage>(log => log.SearchAsync(new AuditQuery(null, null, null, null, null, 1, 50), CancellationToken.None))).Items.Count;

    private async Task<Guid> InvitationAsync(string address, DateTimeOffset createdAt, DateTimeOffset? accept = null, DateTimeOffset? revoke = null, bool expire = false, TimeSpan? lifetime = null)
    {
        var invitation = Invitation.Create(
            createdAt, "manager-1c", ["operator"], InvitationChannel.Email, address, Invitation.Hash(Invitation.NewToken()), lifetime ?? Invitation.DefaultLifetime, null, null);
        Assert.True(await InScopeAsync<IInvitationStore, bool>(store => store.AddAsync(invitation, CancellationToken.None)));
        if (accept is { } acceptedAt)
        {
            Assert.True(await InScopeAsync<IInvitationStore, bool>(store => store.TryAcceptAsync(invitation.Id, Guid.CreateVersion7(), acceptedAt, CancellationToken.None)));
        }

        if (revoke is { } revokedAt)
        {
            Assert.True(await InScopeAsync<IInvitationStore, bool>(store => store.TryRevokeAsync(invitation.Id, revokedAt, CancellationToken.None)));
        }

        if (expire)
        {
            Assert.True(await InScopeAsync<IInvitationStore, bool>(store => store.TryExpireAsync(invitation.Id, invitation.ExpiresAt, CancellationToken.None)));
        }

        return invitation.Id;
    }

    private async Task<Guid> DeletionAsync(DateTimeOffset requestedAt, DeletionEnd end, DateTimeOffset? endedAt)
    {
        Guid user = Guid.CreateVersion7();
        AccountDeletionRequest request = AccountDeletionRequest.Create(user, requestedAt, TimeSpan.FromDays(14));
        Assert.True(await InScopeAsync<IAccountDeletionStore, bool>(store => store.AddAsync(request, CancellationToken.None)));
        switch (end)
        {
            case DeletionEnd.Complete:
                Assert.True(await InScopeAsync<IAccountDeletionStore, bool>(store => store.TryCompleteAsync(request.Id, endedAt!.Value, CancellationToken.None)));
                break;
            case DeletionEnd.Cancel:
                Assert.Equal(AccountDeletionCancelResult.Cancelled, await InScopeAsync<IAccountDeletionStore, AccountDeletionCancelResult>(store => store.TryCancelAsync(user, endedAt!.Value, CancellationToken.None)));
                break;
            case DeletionEnd.Block:
                Assert.True(await InScopeAsync<IAccountDeletionStore, bool>(store => store.TryBlockAsync(request.Id, ["manager-1c"], endedAt!.Value, CancellationToken.None)));
                break;
            case DeletionEnd.None:
                break;
        }

        return request.Id;
    }

    private async Task<IReadOnlyList<Guid>> RequestIdsAsync()
    {
        await using Npgsql.NpgsqlConnection connection = await Fixture.OpenDatabaseAsync();
        await using var command = new Npgsql.NpgsqlCommand("select id from auth.account_deletion_requests", connection);
        var ids = new List<Guid>();
        await using Npgsql.NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }
}
