using AuthService.Core.Abstractions;
using AuthService.Core.Features.FirstSetup;
using AuthService.Domain.FirstSetup;
using AuthService.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PlatformAuth;
using SharedKernel;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// 16.1.1, шаг при старте: нет админа проекта — выпускается код и печатается в журнал (единственное место); админ есть — настройка закрыта и кода нет;
/// проекта нет — ничего не выпускается; Keycloak не ответил — «повторить»; настройка выключена — ничего.
/// </summary>
public sealed class FirstSetupInitializerTests : IDisposable
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private const string AUDIENCE = "sandbox-api";

    private readonly FakeIdentityAdmin _keycloak = new();
    private readonly InMemoryFirstSetupStore _store = new();
    private readonly CapturingLoggerProvider _logs = new();

    public FirstSetupInitializerTests() => _keycloak.SeedAppRoles();

    [Fact]
    public async Task NoAdmin_IssuesCode_PrintsItOnce_AndCodeWorks()
    {
        FirstSetupInitializer initializer = Create();

        Assert.True(await initializer.RunOnceAsync(CancellationToken.None));

        string code = PrintedCode();
        Assert.Matches("^([A-HJ-NP-Z2-9]{5}-){5}[A-HJ-NP-Z2-9]$", code);
        Assert.Equal(FirstSetupAttempt.Accepted, await _store.TryAttemptAsync(FirstSetupState.Hash(code), s_now, 20, CancellationToken.None));
        Assert.True(await _store.IsOpenAsync(s_now, CancellationToken.None));
        Assert.False(await _store.IsOpenAsync(s_now.AddHours(24), CancellationToken.None)); // срок 24 часа
    }

    [Fact]
    public async Task EveryStart_IssuesNewCode_AndOldOneStopsWorking()
    {
        FirstSetupInitializer initializer = Create();
        await initializer.RunOnceAsync(CancellationToken.None);
        string first = PrintedCode();

        await initializer.RunOnceAsync(CancellationToken.None);
        string second = PrintedCode();

        Assert.NotEqual(first, second);
        Assert.Equal(FirstSetupAttempt.Wrong, await _store.TryAttemptAsync(FirstSetupState.Hash(first), s_now, 20, CancellationToken.None));
        Assert.Equal(FirstSetupAttempt.Accepted, await _store.TryAttemptAsync(FirstSetupState.Hash(second), s_now, 20, CancellationToken.None));
    }

    [Fact]
    public async Task AdminExists_ClosesSetup_NoCodeIssued_NothingPrinted()
    {
        AddAdmin();
        await _store.IssueAsync(FirstSetupState.Hash("OLD"), s_now, TimeSpan.FromHours(24), CancellationToken.None);

        Assert.True(await Create().RunOnceAsync(CancellationToken.None));

        Assert.True(_store.IsClosed);
        Assert.Equal(FirstSetupAttempt.Closed, await _store.TryAttemptAsync(FirstSetupState.Hash("OLD"), s_now, 20, CancellationToken.None));
        Assert.DoesNotContain(Messages(), message => message.Contains("ПЕРВИЧНАЯ НАСТРОЙКА", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PeopleButNoDirectAdmin_NoCodeIssued_SetupClosed_WithAHint()
    {
        // Установка, где админы получают роль через группу: людей много, админа с прямой ролью нет — вход уводить на настройку нельзя.
        _keycloak.Add(TestUser.Customer, []);
        await _store.IssueAsync(FirstSetupState.Hash("OLD"), s_now, TimeSpan.FromHours(24), CancellationToken.None);

        Assert.True(await Create().RunOnceAsync(CancellationToken.None));

        Assert.True(_store.IsClosed);
        Assert.Equal(FirstSetupAttempt.Closed, await _store.TryAttemptAsync(FirstSetupState.Hash("OLD"), s_now, 20, CancellationToken.None));
        Assert.DoesNotContain(Messages(), message => message.Contains("ПЕРВИЧНАЯ НАСТРОЙКА", StringComparison.Ordinal));
        Assert.Contains(Messages(), message => message.Contains("add-admin.py", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PeopleButNoDirectAdmin_AllowedBySetting_CodeIsIssued()
    {
        _keycloak.Add(TestUser.Customer, []);

        Assert.True(await Create(allowWithPeople: true).RunOnceAsync(CancellationToken.None));

        Assert.False(string.IsNullOrEmpty(PrintedCode()));
        Assert.True(await _store.IsOpenAsync(s_now, CancellationToken.None));
    }

    [Fact]
    public async Task KeycloakUnavailableForThePeopleCheck_ReportsRetry()
    {
        _keycloak.PeopleSearchUnavailable = true;

        Assert.False(await Create().RunOnceAsync(CancellationToken.None));

        Assert.False(_store.HasCode);
    }

    [Fact]
    public async Task NoProject_NothingIssued_AndItIsNotRetried()
    {
        FirstSetupInitializer initializer = Create(audience: "missing-app");

        Assert.True(await initializer.RunOnceAsync(CancellationToken.None));

        Assert.False(_store.HasCode);
        Assert.Contains(Messages(), message => message.Contains("missing-app", StringComparison.Ordinal));
    }

    [Fact]
    public async Task KeycloakUnavailable_ReportsRetry_NothingIssued()
    {
        _keycloak.RoleUsersUnavailable = true;

        Assert.False(await Create().RunOnceAsync(CancellationToken.None));

        Assert.False(_store.HasCode);
    }

    [Fact]
    public async Task Disabled_RunsNothing()
    {
        FirstSetupInitializer initializer = Create(enabled: false);

        await initializer.StartAsync(CancellationToken.None);
        await initializer.StopAsync(CancellationToken.None);

        Assert.False(_store.HasCode);
    }

    private int _printed;

    private List<string> Messages() => [.. _logs.Entries.Select(entry => entry.Text)];

    public void Dispose() => _logs.Dispose();

    private void AddAdmin() =>
        _keycloak.Add(new TestUser("admin", Guid.CreateVersion7(), "+79990000001", ["admin"], "admin"));

    private string PrintedCode()
    {
        string message = Messages().Skip(_printed).Single(message => message.Contains("ПЕРВИЧНАЯ НАСТРОЙКА", StringComparison.Ordinal));
        _printed = Messages().Count;
        int from = message.IndexOf("код: ", StringComparison.Ordinal) + 5;
        return message[from..(from + 31)];
    }

    private FirstSetupInitializer Create(bool enabled = true, string audience = AUDIENCE, bool allowWithPeople = false)
    {
        ServiceCollection services = new();
        services.AddSingleton<IIdentityAdmin>(_keycloak);
        services.AddSingleton<IFirstSetupStore>(_store);
        services.AddMemoryCache();
        services.AddSingleton(Options.Create(new FirstSetupOptions()));
        services.AddSingleton<TimeProvider>(new FixedTime(s_now));
        services.AddScoped<FirstSetupGate>();
        ILoggerFactory loggers = LoggerFactory.Create(builder => builder.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace));
        return new FirstSetupInitializer(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new FirstSetupOptions { Enabled = enabled, AllowWithExistingPeople = allowWithPeople }),
            Options.Create(new JwtAuthenticationOptions { Audience = audience }),
            new FixedTime(s_now),
            loggers.CreateLogger<FirstSetupInitializer>());
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
