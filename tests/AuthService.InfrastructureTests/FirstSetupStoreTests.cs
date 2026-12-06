using AuthService.Core.Abstractions;
using AuthService.Domain.FirstSetup;
using AuthService.InfrastructureTests.Infrastructure;
using Npgsql;
using Xunit;

namespace AuthService.InfrastructureTests;

/// <summary>
/// Первичная настройка (16.1.1, ADR 0035) на настоящем Postgres: в базе только хеш кода; верный код проходит, неверный нет; лимит попыток держится
/// и при параллельном переборе, и для верного кода после исчерпания; срок и закрытие; новый выпуск заменяет прежний код и обнуляет попытки.
/// </summary>
[Collection(InfrastructureCollection.NAME)]
[Trait("Category", TestCategories.INFRASTRUCTURE)]
public sealed class FirstSetupStoreTests(InfrastructureFixture fixture) : PostgresTest(fixture)
{
    private static readonly TimeSpan s_life = TimeSpan.FromHours(24);

    [Fact]
    public async Task Issue_StoresOnlyTheHash_OnOneRow()
    {
        string code = FirstSetupState.NewCode();
        await IssueAsync(code);

        Assert.Equal(1, await CountAsync());
        Assert.Equal(FirstSetupState.Hash(code), await ScalarAsync<string>("select code_hash from auth.first_setup"));
        Assert.DoesNotContain(
            code,
            string.Join('|', await ScalarAsync<string>("select row_to_json(f)::text from auth.first_setup f")),
            StringComparison.Ordinal);
        Assert.True(await IsOpenAsync(Now));
    }

    [Fact]
    public async Task RightCode_Accepted_WrongCode_Wrong_BothSpendAnAttempt()
    {
        string code = FirstSetupState.NewCode();
        await IssueAsync(code);

        Assert.Equal(FirstSetupAttempt.Wrong, await AttemptAsync(FirstSetupState.NewCode()));
        Assert.Equal(FirstSetupAttempt.Accepted, await AttemptAsync(code));
        Assert.Equal(2, await ScalarAsync<int>("select attempts from auth.first_setup"));
    }

    [Fact]
    public async Task AfterTheLimit_EvenTheRightCodeIsLocked()
    {
        string code = FirstSetupState.NewCode();
        await IssueAsync(code);

        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(FirstSetupAttempt.Wrong, await AttemptAsync(FirstSetupState.NewCode(), max: 5));
        }

        Assert.Equal(FirstSetupAttempt.Locked, await AttemptAsync(code, max: 5));
        Assert.Equal(5, await ScalarAsync<int>("select attempts from auth.first_setup"));
    }

    [Fact]
    public async Task ParallelGuessing_NeverGetsMoreAttemptsThanTheLimit()
    {
        string code = FirstSetupState.NewCode();
        await IssueAsync(code);

        FirstSetupAttempt[] results = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => AttemptAsync(FirstSetupState.NewCode(), max: 10)));

        Assert.Equal(10, results.Count(result => result == FirstSetupAttempt.Wrong));
        Assert.Equal(30, results.Count(result => result == FirstSetupAttempt.Locked));
        Assert.Equal(10, await ScalarAsync<int>("select attempts from auth.first_setup"));
    }

    [Fact]
    public async Task ParallelRightCode_AtTheLimit_IsAcceptedByNoMoreThanTheRemainingAttempts()
    {
        string code = FirstSetupState.NewCode();
        await IssueAsync(code);

        FirstSetupAttempt[] results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => AttemptAsync(code, max: 3)));

        Assert.Equal(3, results.Count(result => result == FirstSetupAttempt.Accepted));
        Assert.Equal(17, results.Count(result => result == FirstSetupAttempt.Locked));
    }

    [Fact]
    public async Task Expired_RightCodeIsRefused_AndSetupIsNotOpen()
    {
        string code = FirstSetupState.NewCode();
        await IssueAsync(code);

        Assert.Equal(FirstSetupAttempt.Accepted, await AttemptAsync(code, now: Now.AddHours(23)));
        Assert.Equal(FirstSetupAttempt.Expired, await AttemptAsync(code, now: Now.AddHours(24)));
        Assert.False(await IsOpenAsync(Now.AddHours(24)));
        Assert.Equal(1, await ScalarAsync<int>("select attempts from auth.first_setup")); // просроченная попытка не расходуется
    }

    [Fact]
    public async Task Closed_RefusesTheRightCode_AndIsNotOpen()
    {
        string code = FirstSetupState.NewCode();
        await IssueAsync(code);

        await InScopeAsync<IFirstSetupStore>(store => store.CloseAsync(Now, CancellationToken.None));

        Assert.Equal(FirstSetupAttempt.Closed, await AttemptAsync(code));
        Assert.False(await IsOpenAsync(Now));
    }

    [Fact]
    public async Task NothingIssued_IsClosed()
    {
        Assert.Equal(FirstSetupAttempt.Closed, await AttemptAsync(FirstSetupState.NewCode()));
        Assert.False(await IsOpenAsync(Now));
        await InScopeAsync<IFirstSetupStore>(store => store.CloseAsync(Now, CancellationToken.None)); // закрыть нечего — не падает
    }

    [Fact]
    public async Task ReIssue_ReplacesTheCode_ResetsAttempts_AndReopens()
    {
        string first = FirstSetupState.NewCode();
        await IssueAsync(first);
        for (int i = 0; i < 3; i++)
        {
            await AttemptAsync(FirstSetupState.NewCode(), max: 3);
        }

        await InScopeAsync<IFirstSetupStore>(store => store.CloseAsync(Now, CancellationToken.None));
        string second = FirstSetupState.NewCode();
        await IssueAsync(second);

        Assert.Equal(1, await CountAsync());
        Assert.Equal(0, await ScalarAsync<int>("select attempts from auth.first_setup"));
        Assert.True(await IsOpenAsync(Now));
        Assert.Equal(FirstSetupAttempt.Wrong, await AttemptAsync(first));
        Assert.Equal(FirstSetupAttempt.Accepted, await AttemptAsync(second));
    }

    [Fact]
    public async Task OnlyOneRowIsPossible()
    {
        await IssueAsync(FirstSetupState.NewCode());

        await using NpgsqlConnection connection = await Fixture.OpenDatabaseAsync();
        await using NpgsqlCommand insert = new(
            "insert into auth.first_setup (id, code_hash, issued_at, expires_at, attempts) values (2, repeat('a', 64), now(), now(), 0)", connection);

        await Assert.ThrowsAsync<PostgresException>(() => insert.ExecuteNonQueryAsync());
    }

    private Task IssueAsync(string code) =>
        InScopeAsync<IFirstSetupStore>(store => store.IssueAsync(FirstSetupState.Hash(code), Now, s_life, CancellationToken.None));

    private Task<FirstSetupAttempt> AttemptAsync(string code, int max = 20, DateTimeOffset? now = null) =>
        InScopeAsync<IFirstSetupStore, FirstSetupAttempt>(store => store.TryAttemptAsync(FirstSetupState.Hash(code), now ?? Now, max, CancellationToken.None));

    private Task<bool> IsOpenAsync(DateTimeOffset now) =>
        InScopeAsync<IFirstSetupStore, bool>(store => store.IsOpenAsync(now, CancellationToken.None));

    private Task<int> CountAsync() => ScalarAsync<int>("select count(*)::int from auth.first_setup");

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using NpgsqlConnection connection = await Fixture.OpenDatabaseAsync();
#pragma warning disable CA2100 // SQL — только константы этого класса.
        await using NpgsqlCommand command = new(sql, connection);
#pragma warning restore CA2100
        return (T)(await command.ExecuteScalarAsync())!;
    }
}
