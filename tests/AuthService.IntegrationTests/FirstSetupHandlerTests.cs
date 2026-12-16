using AuthService.Contracts.Auth;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.FirstSetup;
using AuthService.Core.Features.Installation;
using AuthService.Domain.AuditLog;
using AuthService.Domain.FirstSetup;
using AuthService.IntegrationTests.Infrastructure;
using CSharpFunctionalExtensions;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using PlatformAuth;
using SharedKernel;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// 16.1.1, шаг 2: создание первого админа. Верный код создаёт одного админа с ролью, паролем, меткой владельца и включённым вторым фактором; закрытая настройка — 404;
/// неверный, просроченный и исчерпанный код — один и тот же 403; опечатка не тратит попытку; сбой на любом шаге откатывает созданного человека и открывает настройку
/// снова; два одновременных запроса с верным кодом создают одного админа; ни пароль, ни код не попадают в журнал действий и логи.
/// </summary>
public sealed class FirstSetupHandlerTests : IDisposable
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private const string AUDIENCE = "sandbox-api";
    private const string PASSWORD = "Correct-Horse-Battery-9";

    private readonly FakeIdentityAdmin _keycloak = new();
    private readonly InMemoryFirstSetupStore _store = new();
    private readonly FakeProjectAdminSecondFactor _factor = new();
    private readonly InMemoryAuditLog _audit = new();
    private readonly CapturingLoggerProvider _logs = new();
    private string _code = string.Empty;
    private bool _staff;

    public FirstSetupHandlerTests() => _keycloak.SeedAppRoles();

    public void Dispose() => _logs.Dispose();

    [Fact]
    public async Task Gate_Disabled_IsClosedEvenWithAnOpenCodeInDatabase()
    {
        await IssueAsync();
        FirstSetupGate gate = new(_store, Options.Create(new FirstSetupOptions { Enabled = false }), new FixedTime(s_now), new MemoryCache(new MemoryCacheOptions()));

        Assert.False(await gate.IsOpenAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task IsNeeded_OpenCodeInDatabase_DependsOnEnabledSetting(bool enabled, bool expected)
    {
        await IssueAsync(); // код выпущен и открыт в базе (как остаётся после выключения настройки, 20.11)
        FirstSetupGate gate = new(_store, Options.Create(new FirstSetupOptions { Enabled = enabled }), new FixedTime(s_now), new MemoryCache(new MemoryCacheOptions()));
        FirstSetupAvailability availability = new(
            gate, _keycloak, Options.Create(new JwtAuthenticationOptions { Audience = AUDIENCE }), new MemoryCache(new MemoryCacheOptions()),
            Options.Create(new FirstSetupOptions { Enabled = enabled }));

        Assert.Equal(expected, await availability.IsNeededAsync(CancellationToken.None));
    }

    [Fact]
    public async Task RightCode_CreatesOneAdmin_WithRolePasswordOwnerMarkAndSecondFactor()
    {
        await IssueAsync();

        Result<FirstSetupResponse, Error> result = await HandleAsync(Request(email: "  Owner@Example.COM "));

        Assert.True(result.IsSuccess);
        Assert.Equal("owner@example.com", result.Value.Login);
        Assert.True(result.Value.OwnerProtected);
        IdentityUser user = (await _keycloak.GetUserAsync(result.Value.UserId, CancellationToken.None)).Value;
        Assert.Equal(("owner@example.com", "owner@example.com", true), (user.Username, user.Email, user.EmailVerified));
        Assert.Equal("admin", user.ActiveMode);
        Assert.Contains("admin", (await _keycloak.GetClientRolesAsync(user.Id, AUDIENCE, CancellationToken.None)).Value);
        Assert.Equal(PASSWORD, _keycloak.Passwords[user.Id]);
        Assert.Equal("protected", _keycloak.CreatedAttributes[user.Id]["platform.owner"]);
        Assert.True(_factor.Current.Enabled);
        Assert.True(_store.IsClosed);
        Assert.True((await ProjectAdmins.AnyAsync(_keycloak, AUDIENCE, CancellationToken.None)).Value);
    }

    [Fact]
    public async Task OnStaffInstance_CreatesMainAdmin_WithMarkAndRole_WithoutOwnerProtectionAndWithoutProjectSecondFactorSetting()
    {
        _staff = true;
        await IssueAsync();

        Result<FirstSetupResponse, Error> result = await HandleAsync(Request(protectOwner: true));

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.OwnerProtected);
        IReadOnlyDictionary<string, string> attributes = _keycloak.CreatedAttributes[result.Value.UserId];
        Assert.Equal("true", attributes["main_admin"]);
        Assert.DoesNotContain("platform.owner", attributes.Keys);
        Assert.Contains("admin", (await _keycloak.GetClientRolesAsync(result.Value.UserId, AUDIENCE, CancellationToken.None)).Value);
        Assert.False(_factor.Current.Enabled);
        Assert.True(_store.IsClosed);
    }

    [Fact]
    public async Task OnProjectInstance_NoMainAdminMark()
    {
        await IssueAsync();

        Result<FirstSetupResponse, Error> result = await HandleAsync(Request());

        Assert.DoesNotContain("main_admin", _keycloak.CreatedAttributes[result.Value.UserId].Keys);
    }

    [Fact]
    public async Task WithPhone_LoginIsThePhone_AndProtectionCanBeOff()
    {
        await IssueAsync();

        Result<FirstSetupResponse, Error> result = await HandleAsync(Request(phone: "8 (999) 123-45-67", protectOwner: false));

        Assert.Equal("79991234567", result.Value.Login);
        Assert.False(result.Value.OwnerProtected);
        IReadOnlyDictionary<string, string> attributes = _keycloak.CreatedAttributes[result.Value.UserId];
        Assert.Equal("+79991234567", attributes["phone"]);
        Assert.DoesNotContain("platform.owner", attributes.Keys);
    }

    [Fact]
    public async Task CodeIsCaseAndSeparatorInsensitive()
    {
        await IssueAsync();

        Result<FirstSetupResponse, Error> result = await HandleAsync(Request(code: _code.ToLowerInvariant().Replace("-", " ", StringComparison.Ordinal)));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task NothingIssued_Is404_AndNothingIsCreated()
    {
        Result<FirstSetupResponse, Error> result = await HandleAsync(Request(code: "ABCDE-FGHJK-LMNPQ-RSTUV-WXYZ2-3"));

        Assert.Equal("first_setup.closed", result.Error.Messages[0].Code);
        Assert.Equal(ErrorType.NOT_FOUND, result.Error.Type);
        Assert.False((await ProjectAdmins.AnyAsync(_keycloak, AUDIENCE, CancellationToken.None)).Value);
    }

    [Fact]
    public async Task WrongAndLockedCodes_LookTheSame()
    {
        await IssueAsync();
        Error wrong = (await HandleAsync(Request(code: FirstSetupState.NewCode()))).Error;

        await IssueAsync();
        for (int i = 0; i < 20; i++)
        {
            await HandleAsync(Request(code: FirstSetupState.NewCode()));
        }

        Error locked = (await HandleAsync(Request(code: _code))).Error; // исчерпано: даже верный код

        Assert.All(new[] { wrong, locked }, error =>
        {
            Assert.Equal(ErrorType.AUTHORIZATION, error.Type);
            Assert.Equal("first_setup.code_rejected", error.Messages[0].Code);
            Assert.Equal(wrong.GetMessage(), error.GetMessage());
        });
        Assert.False((await ProjectAdmins.AnyAsync(_keycloak, AUDIENCE, CancellationToken.None)).Value);
    }

    [Fact]
    public async Task ExpiredCode_ClosesTheDoor_To404()
    {
        await _store.IssueAsync(FirstSetupState.Hash(FirstSetupState.NewCode()), s_now.AddHours(-30), TimeSpan.FromHours(24), CancellationToken.None);

        Assert.Equal(ErrorType.NOT_FOUND, (await HandleAsync(Request(code: "ABCDE-FGHJK"))).Error.Type);
    }

    [Theory]
    [InlineData("not-an-email", PASSWORD, null)]
    [InlineData("owner@example.com", "short", null)]
    [InlineData("owner@example.com", PASSWORD, "12ab")]
    public async Task BadForm_Is400_AndDoesNotSpendAnAttempt(string email, string password, string? phone)
    {
        await IssueAsync();

        Result<FirstSetupResponse, Error> result = await HandleAsync(Request(email: email, password: password, phone: phone));

        Assert.Equal(ErrorType.VALIDATION, result.Error.Type);
        Assert.Equal(0, _store.Attempts);
    }

    [Fact]
    public async Task AdminAppearedMeanwhile_Is404_ClosedForGood_NothingCreated()
    {
        await IssueAsync();
        _keycloak.Add(new TestUser("admin", Guid.CreateVersion7(), "+79990000001", ["admin"], "admin"));
        int accounts = _keycloak.CreatedAttributes.Count;

        Result<FirstSetupResponse, Error> result = await HandleAsync(Request());

        Assert.Equal(ErrorType.NOT_FOUND, result.Error.Type);
        Assert.True(_store.IsClosed);
        Assert.Equal(accounts, _keycloak.CreatedAttributes.Count);
        Assert.Equal(ErrorType.NOT_FOUND, (await HandleAsync(Request())).Error.Type); // и повторно — закрыто
    }

    [Fact]
    public async Task PasswordRejected_RollsBackTheUser_ReopensSetup_AndRetryWorks()
    {
        await IssueAsync();
        _keycloak.RejectedPasswords.Add(PASSWORD);

        Result<FirstSetupResponse, Error> first = await HandleAsync(Request());

        Assert.Equal("first_setup.password_rejected", first.Error.Messages[0].Code);
        Assert.Empty(_keycloak.Passwords);
        Assert.False((await _keycloak.FindUserExactAsync("owner@example.com", CancellationToken.None)).Value is not null); // откат: человека нет
        Assert.False(_store.IsClosed);

        Result<FirstSetupResponse, Error> second = await HandleAsync(Request(password: "Another-Strong-Pass-77"));

        Assert.True(second.IsSuccess);
        Assert.Equal(2, _store.Attempts); // каждая отправка с верным кодом расходует попытку
    }

    [Fact]
    public async Task ContactTaken_Is409_AndSetupStaysOpen()
    {
        await IssueAsync();
        // Чужой аккаунт без роли админа уже занял эту почту.
        await _keycloak.CreateUserAsync(new NewUser("owner@example.com", "owner@example.com", true, new Dictionary<string, string>()), CancellationToken.None);

        Result<FirstSetupResponse, Error> result = await HandleAsync(Request());

        Assert.Equal(ErrorType.CONFLICT, result.Error.Type);
        Assert.Equal("first_setup.contact_taken", result.Error.Messages[0].Code);
        Assert.False(_store.IsClosed);
        Assert.False((await ProjectAdmins.AnyAsync(_keycloak, AUDIENCE, CancellationToken.None)).Value);
    }

    [Fact]
    public async Task SecondFactorCannotBeEnabled_NoAdminIsCreated_SetupReopened()
    {
        await IssueAsync();
        _factor.Failure = Error.Failure("second_factor_settings.not_installed", "Нет плагина.");

        Result<FirstSetupResponse, Error> result = await HandleAsync(Request());

        Assert.Equal("first_setup.second_factor_not_enabled", result.Error.Messages[0].Code);
        Assert.Contains("Нет плагина.", result.Error.Messages[0].Message, StringComparison.Ordinal);
        Assert.False((await ProjectAdmins.AnyAsync(_keycloak, AUDIENCE, CancellationToken.None)).Value);
        Assert.Empty(_keycloak.CreatedAttributes);
        Assert.False(_store.IsClosed);
    }

    [Fact]
    public async Task KeycloakDown_AtCreation_Fails_NothingCreated_SetupReopened()
    {
        await IssueAsync();
        _keycloak.CreateUnavailable = true;

        Result<FirstSetupResponse, Error> result = await HandleAsync(Request());

        Assert.True(result.IsFailure);
        Assert.Empty(_keycloak.CreatedAttributes);
        Assert.False(_store.IsClosed);
    }

    [Fact]
    public async Task ExceptionAfterTheUserIsCreated_RollsBack_AndRetryIsNotBlockedByAnOrphan()
    {
        await IssueAsync();
        _keycloak.SetPasswordThrows = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => HandleAsync(Request()));

        Assert.False(_store.IsClosed); // настройка снова открыта
        Assert.Null((await _keycloak.FindUserExactAsync("owner@example.com", CancellationToken.None)).Value); // недосозданного человека нет
        _keycloak.SetPasswordThrows = false;
        Assert.True((await HandleAsync(Request())).IsSuccess); // и повтор с той же почтой проходит
    }

    [Fact]
    public async Task TwoParallelRequestsWithTheRightCode_CreateExactlyOneAdmin()
    {
        await IssueAsync();

        Result<FirstSetupResponse, Error>[] results = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(i => HandleAsync(Request(email: $"owner{i}@example.com"))));

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Assert.All(results.Where(result => result.IsFailure), result => Assert.Equal(ErrorType.NOT_FOUND, result.Error.Type));
        Assert.Single(_keycloak.CreatedAttributes);
    }

    [Fact]
    public async Task AuditHasNoSecrets_AndLogsNeverContainPasswordOrCode()
    {
        await IssueAsync();

        Result<FirstSetupResponse, Error> result = await HandleAsync(Request(email: "owner@example.com", phone: "+7 999 123-45-67"));

        AuditEntry entry = Assert.Single(_audit.Entries);
        Assert.Equal(("FirstAdminCreated", "user", result.Value.UserId), (entry.Action, entry.ObjectType, entry.ObjectId));
        Assert.Null(entry.ObjectName);
        Assert.Null(entry.ActorId);
        string everything = entry.Changes + entry.ActorName + string.Join('|', _logs.Entries.Select(log => log.Everything));
        foreach (string secret in new[] { PASSWORD, _code, FirstSetupState.Normalize(_code), "owner@example.com", "79991234567" })
        {
            Assert.DoesNotContain(secret, everything, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task AuditFailure_DoesNotStopCreation()
    {
        await IssueAsync();
        _audit.Broken = true;

        Assert.True((await HandleAsync(Request())).IsSuccess);
    }

    private async Task IssueAsync()
    {
        _code = FirstSetupState.NewCode();
        await _store.IssueAsync(FirstSetupState.Hash(_code), s_now, TimeSpan.FromHours(24), CancellationToken.None);
    }

    private FirstSetupRequest Request(
        string? code = null,
        string email = "owner@example.com",
        string? phone = null,
        string password = PASSWORD,
        bool? protectOwner = null) =>
        new(code ?? _code, email, phone, password, protectOwner);

    private async Task<Result<FirstSetupResponse, Error>> HandleAsync(FirstSetupRequest request)
    {
        ServiceCollection services = new();
        services.AddSingleton<IIdentityAdmin>(_keycloak);
        services.AddSingleton<IFirstSetupStore>(_store);
        services.AddSingleton<IProjectAdminSecondFactor>(_factor);
        services.AddSingleton<IAuditLog>(_audit);
        services.AddSingleton<IValidator<FirstSetupRequest>, FirstSetupRequestValidator>();
        ILoggerFactory loggers = LoggerFactory.Create(builder => builder.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace));
        FirstSetupGate gate = new(_store, Options.Create(new FirstSetupOptions()), new FixedTime(s_now), new MemoryCache(new MemoryCacheOptions()));
        FirstSetupHandler handler = new(
            gate,
            new FirstSetupAvailability(gate, _keycloak, Options.Create(new JwtAuthenticationOptions { Audience = AUDIENCE }), new MemoryCache(new MemoryCacheOptions()), Options.Create(new FirstSetupOptions())),
            _keycloak,
            _factor,
            _audit,
            new FirstSetupRequestValidator(),
            Options.Create(new JwtAuthenticationOptions { Audience = AUDIENCE }),
            Options.Create(new InstallationOptions { Role = _staff ? InstallationOptions.ROLE_STAFF : InstallationOptions.ROLE_PROJECT }),
            new FixedTime(s_now),
            loggers.CreateLogger<FirstSetupHandler>());
        return await handler.HandleAsync(request, CancellationToken.None);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
