using AuthService.Core.Abstractions;
using AuthService.Domain.Invitations;
using AuthService.InfrastructureTests.Infrastructure;
using Npgsql;
using Xunit;

namespace AuthService.InfrastructureTests;

/// <summary>
/// Приглашения сотрудников (14.7) на настоящем Postgres: роли и поля без потерь, только хеш токена в таблице, один ожидающий на адрес, и главное —
/// переходы состояния атомарны: из двух одновременных принятий побеждает одно, отозванное не принимается, просроченное не принимается.
/// </summary>
[Collection(InfrastructureCollection.NAME)]
[Trait("Category", TestCategories.INFRASTRUCTURE)]
public sealed class InvitationStoreTests(InfrastructureFixture fixture) : PostgresTest(fixture)
{
    private static readonly Guid s_user = Guid.CreateVersion7();
    private static readonly Guid s_other = Guid.CreateVersion7();

    [Fact]
    public async Task AddFind_RoundTripsFields_AndOnlyHashIsStored()
    {
        string token = Invitation.NewToken();
        Invitation invitation = NewInvitation("a@example.com", token: token, roles: ["operator", "accountant"]);

        Assert.True(await AddAsync(invitation));

        Invitation byHash = (await FindByTokenAsync(token))!;
        Assert.Equal(invitation.Id, byHash.Id);
        Assert.Equal(["operator", "accountant"], byHash.Roles);
        Assert.Equal((InvitationChannel.Email, InvitationStatus.Pending, "a@example.com"), (byHash.Channel, byHash.Status, byHash.Address));
        Assert.Equal(Now + TimeSpan.FromDays(7), byHash.ExpiresAt);
        Assert.Null(await FindByTokenAsync("another-token"));
        Assert.DoesNotContain(token, await DumpAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnePendingPerAddress_SecondAddReturnsFalse_ButOtherAddressOrAppOrStatusIsFine()
    {
        Assert.True(await AddAsync(NewInvitation("a@example.com")));

        Assert.False(await AddAsync(NewInvitation("a@example.com")));
        Assert.True(await AddAsync(NewInvitation("b@example.com")));
        Assert.True(await AddAsync(NewInvitation("a@example.com", clientId: "other-app")));

        Invitation first = (await FindPendingAsync("manager-1c", "a@example.com"))!;
        Assert.True(await RevokeAsync(first.Id));
        Assert.True(await AddAsync(NewInvitation("a@example.com"))); // отозванное адрес не занимает
    }

    [Fact]
    public async Task Accept_TwentyAtOnce_ExactlyOneWins()
    {
        Invitation invitation = NewInvitation("a@example.com");
        await AddAsync(invitation);

        bool[] results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => AcceptAsync(invitation.Id, s_user, Now.AddMinutes(1))));

        Assert.Equal(1, results.Count(result => result));
        Invitation stored = (await FindAsync(invitation.Id))!;
        Assert.Equal((InvitationStatus.Accepted, s_user), (stored.Status, stored.AcceptedBy));
    }

    [Fact]
    public async Task Accept_AndRevokeAtOnce_ExactlyOneWins()
    {
        for (int round = 0; round < 10; round++)
        {
            Invitation invitation = NewInvitation($"r{round}@example.com");
            await AddAsync(invitation);

            Task<bool> accept = AcceptAsync(invitation.Id, s_user, Now.AddMinutes(1));
            Task<bool> revoke = RevokeAsync(invitation.Id);
            bool[] results = await Task.WhenAll(accept, revoke);

            Assert.Equal(1, results.Count(result => result)); // отозванное не принято, принятое не отозвано
        }
    }

    [Fact]
    public async Task Accept_Expired_Refused_ExpireClosesOnce()
    {
        Invitation invitation = NewInvitation("a@example.com", lifetime: TimeSpan.FromDays(1));
        await AddAsync(invitation);
        DateTimeOffset later = Now.AddDays(2);

        Assert.False(await AcceptAsync(invitation.Id, s_user, later));
        bool[] expired = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => ExpireAsync(invitation.Id, later)));

        Assert.Equal(1, expired.Count(result => result)); // «просрочено» считается один раз
        Assert.Equal(InvitationStatus.Expired, (await FindAsync(invitation.Id))!.Status);
    }

    [Fact]
    public async Task Expire_NotYetExpired_DoesNothing()
    {
        Invitation invitation = NewInvitation("a@example.com");
        await AddAsync(invitation);

        Assert.False(await ExpireAsync(invitation.Id, Now.AddDays(1)));
        Assert.Equal(InvitationStatus.Pending, (await FindAsync(invitation.Id))!.Status);
    }

    [Fact]
    public async Task Reopen_OnlyForTheOneWhoAccepted()
    {
        Invitation invitation = NewInvitation("a@example.com");
        await AddAsync(invitation);
        await AcceptAsync(invitation.Id, s_user, Now.AddMinutes(1));

        Assert.False(await ReopenAsync(invitation.Id, s_other));
        Assert.True(await ReopenAsync(invitation.Id, s_user));

        Invitation stored = (await FindAsync(invitation.Id))!;
        Assert.Equal(InvitationStatus.Pending, stored.Status);
        Assert.Null(stored.AcceptedBy);
        Assert.True(await AcceptAsync(invitation.Id, s_other, Now.AddMinutes(2)));
    }

    [Fact]
    public async Task Renew_ChangesTokenAndExpiry_OldTokenGone_ExpiredRevivesRevokedDoesNot()
    {
        string oldToken = Invitation.NewToken();
        Invitation invitation = NewInvitation("a@example.com", token: oldToken, lifetime: TimeSpan.FromDays(1));
        await AddAsync(invitation);
        await ExpireAsync(invitation.Id, Now.AddDays(2));
        string newToken = Invitation.NewToken();

        Assert.True(await RenewAsync(invitation.Id, newToken, Now.AddDays(9)));

        Assert.Null(await FindByTokenAsync(oldToken));
        Invitation renewed = (await FindByTokenAsync(newToken))!;
        Assert.Equal((InvitationStatus.Pending, Now.AddDays(9)), (renewed.Status, renewed.ExpiresAt));

        await RevokeAsync(invitation.Id);
        Assert.False(await RenewAsync(invitation.Id, Invitation.NewToken(), Now.AddDays(9)));
    }

    [Fact]
    public async Task Renew_WhenAnotherPendingTookTheAddress_ReturnsFalse()
    {
        Invitation old = NewInvitation("a@example.com", lifetime: TimeSpan.FromDays(1));
        await AddAsync(old);
        await ExpireAsync(old.Id, Now.AddDays(2));
        await AddAsync(NewInvitation("a@example.com")); // новое ожидающее на тот же адрес

        Assert.False(await RenewAsync(old.Id, Invitation.NewToken(), Now.AddDays(9)));
        Assert.Equal(InvitationStatus.Expired, (await FindAsync(old.Id))!.Status);
    }

    [Fact]
    public async Task List_OnlyTheApp_NewestFirst_WithLimit()
    {
        for (int i = 0; i < 5; i++)
        {
            await AddAsync(NewInvitation($"u{i}@example.com", createdAt: Now.AddMinutes(i)));
        }

        await AddAsync(NewInvitation("x@example.com", clientId: "other-app"));

        IReadOnlyList<Invitation> list = await InScopeAsync<IInvitationStore, IReadOnlyList<Invitation>>(store => store.ListAsync("manager-1c", 3, CancellationToken.None));

        Assert.Equal(["u4@example.com", "u3@example.com", "u2@example.com"], list.Select(item => item.Address));
    }

    private static Invitation NewInvitation(
        string address,
        string clientId = "manager-1c",
        string? token = null,
        string[]? roles = null,
        TimeSpan? lifetime = null,
        DateTimeOffset? createdAt = null) =>
        Invitation.Create(
            createdAt ?? Now,
            clientId,
            roles ?? ["operator"],
            InvitationChannel.Email,
            address,
            Invitation.Hash(token ?? Invitation.NewToken()),
            lifetime ?? Invitation.DefaultLifetime,
            s_other,
            "+79990000007");

    private Task<bool> AddAsync(Invitation invitation) =>
        InScopeAsync<IInvitationStore, bool>(store => store.AddAsync(invitation, CancellationToken.None));

    private Task<Invitation?> FindAsync(Guid id) =>
        InScopeAsync<IInvitationStore, Invitation?>(store => store.FindAsync(id, CancellationToken.None));

    private Task<Invitation?> FindByTokenAsync(string token) =>
        InScopeAsync<IInvitationStore, Invitation?>(store => store.FindByTokenHashAsync(Invitation.Hash(token), CancellationToken.None));

    private Task<Invitation?> FindPendingAsync(string clientId, string address) =>
        InScopeAsync<IInvitationStore, Invitation?>(store => store.FindPendingAsync(clientId, InvitationChannel.Email, address, CancellationToken.None));

    private Task<bool> AcceptAsync(Guid id, Guid userId, DateTimeOffset now) =>
        InScopeAsync<IInvitationStore, bool>(store => store.TryAcceptAsync(id, userId, now, CancellationToken.None));

    private Task<bool> ReopenAsync(Guid id, Guid userId) =>
        InScopeAsync<IInvitationStore, bool>(store => store.TryReopenAsync(id, userId, CancellationToken.None));

    private Task<bool> RevokeAsync(Guid id) =>
        InScopeAsync<IInvitationStore, bool>(store => store.TryRevokeAsync(id, Now, CancellationToken.None));

    private Task<bool> ExpireAsync(Guid id, DateTimeOffset now) =>
        InScopeAsync<IInvitationStore, bool>(store => store.TryExpireAsync(id, now, CancellationToken.None));

    private Task<bool> RenewAsync(Guid id, string token, DateTimeOffset expiresAt) =>
        InScopeAsync<IInvitationStore, bool>(store => store.TryRenewAsync(id, Invitation.Hash(token), expiresAt, CancellationToken.None));

    // Вся таблица одним текстом: проверка, что токен в базе нигде не лежит открытым.
    private async Task<string> DumpAsync()
    {
        await using NpgsqlConnection connection = await Fixture.OpenDatabaseAsync();
        await using var command = new NpgsqlCommand("select coalesce(string_agg(t::text, E'\\n'), '') from auth.invitations t", connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }
}
