using AuthService.Core.Abstractions;
using AuthService.Core.Features.FirstSetup;
using AuthService.Domain.FirstSetup;
using Microsoft.Extensions.Options;
using Xunit;

namespace AuthService.UnitTests;

/// <summary>16.1.1: код первичной настройки (вид, случайность, приведение ввода, хеш), «дверь» над хранилищем и проверка настроек.</summary>
public sealed class FirstSetupTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NewCode_Is128BitsInGroupsWithoutAmbiguousCharacters()
    {
        string[] codes = [.. Enumerable.Range(0, 500).Select(_ => FirstSetupState.NewCode())];

        Assert.Equal(500, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.All(codes, code =>
        {
            Assert.Matches("^([A-HJ-NP-Z2-9]{5}-){5}[A-HJ-NP-Z2-9]$", code); // 26 знаков по 5 бит = 130 бит ≥ 128; без I, O, 0, 1
            Assert.Equal(26, FirstSetupState.Normalize(code).Length);
        });
    }

    [Theory]
    [InlineData("abcde-fghjk", "ABCDEFGHJK")]
    [InlineData("  ab cd\te\r\nfg-hjk ", "ABCDEFGHJK")]
    [InlineData("", "")]
    public void Normalize_DropsSeparators_UppercasesLetters(string input, string expected) =>
        Assert.Equal(expected, FirstSetupState.Normalize(input));

    [Fact]
    public void Hash_IsSha256Hex_OfNormalizedCode_NotTheCode()
    {
        string hash = FirstSetupState.Hash("abc");

        Assert.Equal(FirstSetupState.Hash("A-B-C"), hash); // регистр и дефисы не важны
        Assert.Equal(FirstSetupState.HASH_LENGTH, hash.Length);
        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.NotEqual(FirstSetupState.Hash("abd"), hash);
        Assert.DoesNotContain("ABC", hash, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Issue_SetsExpiryFromLifetime_AndStartsClean()
    {
        FirstSetupState state = FirstSetupState.Issue(FirstSetupState.Hash("x"), s_now, TimeSpan.FromHours(24));

        Assert.Equal(s_now.AddHours(24), state.ExpiresAt);
        Assert.Equal(0, state.Attempts);
        Assert.Null(state.ClosedAt);
        Assert.Equal(FirstSetupState.ROW_ID, state.Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Gate_EmptyCode_IsWrong_WithoutTouchingTheStore(string? code)
    {
        RecordingStore store = new();

        Assert.Equal(FirstSetupAttempt.Wrong, await Gate(store).CheckCodeAsync(code, CancellationToken.None));
        Assert.Empty(store.Hashes);
    }

    [Fact]
    public async Task Gate_HugeInput_IsWrong_WithoutTouchingTheStore()
    {
        RecordingStore store = new();

        Assert.Equal(FirstSetupAttempt.Wrong, await Gate(store).CheckCodeAsync(new string('A', 65), CancellationToken.None));
        Assert.Empty(store.Hashes);
    }

    [Fact]
    public async Task Gate_PassesNormalizedHash_AndTheConfiguredLimit()
    {
        RecordingStore store = new() { Result = FirstSetupAttempt.Accepted };

        FirstSetupAttempt result = await Gate(store, maxAttempts: 7).CheckCodeAsync("ab-cde fgh", CancellationToken.None);

        Assert.Equal(FirstSetupAttempt.Accepted, result);
        Assert.Equal(FirstSetupState.Hash("ABCDEFGH"), Assert.Single(store.Hashes));
        Assert.Equal(7, store.LastMax);
        Assert.Equal(s_now, store.LastNow);
    }

    [Fact]
    public void Options_DefaultsAreProduction_AndOutOfRangeValuesAreRejected()
    {
        FirstSetupOptionsValidator validator = new();

        Assert.True(validator.Validate(null, new FirstSetupOptions()).Succeeded);
        Assert.Equal(TimeSpan.FromHours(24), new FirstSetupOptions().CodeLifetime);
        Assert.Equal(20, new FirstSetupOptions().MaxAttempts);
        Assert.False(validator.Validate(null, new FirstSetupOptions { CodeLifetimeHours = 0 }).Succeeded);
        Assert.False(validator.Validate(null, new FirstSetupOptions { CodeLifetimeHours = 169 }).Succeeded);
        Assert.False(validator.Validate(null, new FirstSetupOptions { MaxAttempts = 2 }).Succeeded);
        Assert.False(validator.Validate(null, new FirstSetupOptions { MaxAttempts = 101 }).Succeeded);
        Assert.False(validator.Validate(null, new FirstSetupOptions { RetryEverySeconds = 0 }).Succeeded);
        Assert.False(validator.Validate(null, new FirstSetupOptions { MaxStartupAttempts = 0 }).Succeeded);
    }

    private static FirstSetupGate Gate(RecordingStore store, int maxAttempts = 20) =>
        new(store, Options.Create(new FirstSetupOptions { MaxAttempts = maxAttempts }), new FixedTime(s_now));

    private sealed class RecordingStore : IFirstSetupStore
    {
        public FirstSetupAttempt Result { get; init; } = FirstSetupAttempt.Wrong;

        public List<string> Hashes { get; } = [];

        public int LastMax { get; private set; }

        public DateTimeOffset LastNow { get; private set; }

        public Task IssueAsync(string codeHash, DateTimeOffset now, TimeSpan lifetime, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<FirstSetupAttempt> TryAttemptAsync(string codeHash, DateTimeOffset now, int maxAttempts, CancellationToken cancellationToken)
        {
            Hashes.Add(codeHash);
            LastMax = maxAttempts;
            LastNow = now;
            return Task.FromResult(Result);
        }

        public Task CloseAsync(DateTimeOffset now, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> IsOpenAsync(DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(false);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
