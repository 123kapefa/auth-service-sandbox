using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PlatformAuth;
using PlatformAuth.Errors;
using Xunit;

namespace Shared.UnitTests;

/// <summary>Подтверждение действий (step-up, 17.5, ADR 0031): уровень из claim step_up, свежесть из auth_time и mfa_at, ответ 401 auth.step_up_required.</summary>
public sealed class StepUpTests
{
    private const string CANCEL = "orders.cancel";
    private const string VIEW = "orders.view";
    private static readonly DateTimeOffset _now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
    private static readonly StepUpOptions _fiveMinutes = new();

    [Theory]
    [InlineData(10, true)]
    [InlineData(299, true)]
    [InlineData(300, false)]
    [InlineData(3600, false)]
    public void Recent_FreshOnlyWithinTheLimit(int secondsAgo, bool fresh) =>
        Assert.Equal(fresh, Demand(User(level: "recent", authAgo: secondsAgo)) is null);

    [Fact]
    public void Recent_NoAuthTime_NotFresh() =>
        Assert.Equal(new StepUpDemand("recent", 300), Demand(User(level: "recent", authAgo: null)));

    [Fact]
    public void NoLevelForPermission_NoDemand()
    {
        Assert.Null(StepUp.DemandFor(User(level: "recent", authAgo: 9999), VIEW, _now, _fiveMinutes));
        Assert.Null(Demand(User(level: null, authAgo: 9999)));
        Assert.Null(Demand(User(level: "none", authAgo: 9999)));
    }

    [Fact]
    public void ServiceToken_NeverDemandsStepUp()
    {
        ClaimsPrincipal service = User(level: "second-factor", authAgo: null, extra: new Claim(AuthClaims.CLIENT_ID, "service-orders"));

        Assert.Null(Demand(service));
    }

    [Fact]
    public void SecondFactor_NeedsFactorInThisLogin()
    {
        // Вошли только паролем: auth_time свежий, фактора нет.
        Assert.Equal(new StepUpDemand("second-factor", 300), Demand(User(level: "second-factor", authAgo: 10, mfaAgo: null)));
        // Фактор в этом же входе (за минуту до его конца).
        Assert.Null(Demand(User(level: "second-factor", authAgo: 10, mfaAgo: 70)));
        // Фактор был во вчерашнем входе, сегодня вошли только паролем.
        Assert.Equal(new StepUpDemand("second-factor", 300), Demand(User(level: "second-factor", authAgo: 10, mfaAgo: 86400)));
        // Фактор из этого входа, но вход старый.
        Assert.Equal(new StepUpDemand("second-factor", 300), Demand(User(level: "second-factor", authAgo: 600, mfaAgo: 610)));
    }

    [Fact]
    public void SecondFactor_ToleranceEdge()
    {
        Assert.Null(Demand(User(level: "second-factor", authAgo: 10, mfaAgo: 10 + StepUp.SECOND_FACTOR_TOLERANCE_SECONDS)));
        Assert.NotNull(Demand(User(level: "second-factor", authAgo: 10, mfaAgo: 11 + StepUp.SECOND_FACTOR_TOLERANCE_SECONDS)));
    }

    [Fact]
    public void SecondFactor_AfterPasswordRelogin_ZeroMfaAtIsNoFactor()
    {
        // Сначала вошли с фактором (mfa_at — недавно), затем повторно паролем: сервер входа пишет 0 — прошлый фактор новому входу не засчитывается.
        Assert.Equal(new StepUpDemand("second-factor", 300), Demand(User(level: "second-factor", authAgo: 5, extra: new Claim(AuthClaims.MFA_AT, "0"))));
        Assert.Equal(new StepUpDemand("second-factor", 300), Demand(User(level: "second-factor", authAgo: 5, mfaAgo: 86400)));
    }

    [Theory]
    [InlineData(299, true)]
    [InlineData(300, false)]
    public void SecondFactor_FreshnessIsFromTheLatestOfLoginAndFactor(int factorAgo, bool fresh) =>
        // Вход давно (400 с), фактор повторно предъявлен позже, внутри допуска: свежесть считается от фактора.
        Assert.Equal(fresh, Demand(User(level: "second-factor", authAgo: 400, mfaAgo: factorAgo)) is null);

    [Fact]
    public void UnknownLevel_IsTreatedAsStrictest() =>
        Assert.Equal("second-factor", StepUp.LevelOf(User(level: "retina-scan", authAgo: 0), CANCEL));

    [Fact]
    public void BrokenClaim_IsNoLevel() =>
        Assert.Null(StepUp.LevelOf(new ClaimsPrincipal(new ClaimsIdentity([new(AuthClaims.STEP_UP, "не json", "JSON")], "test")), CANCEL));

    [Fact]
    public async Task Policy_WithoutPermission_Is403NotStepUp()
    {
        // Права нет — «подтвердите» не поможет: обычный отказ.
        ServiceProvider services = Services();
        ClaimsPrincipal user = User(level: "recent", authAgo: 9999, permissions: [VIEW]);

        AuthorizationResult result = await services.GetRequiredService<IAuthorizationService>().AuthorizeAsync(user, PermissionExtensions.ToPolicyName(CANCEL));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Failure!.FailedRequirements, requirement => requirement is PermissionRequirement);
        Assert.DoesNotContain(result.Failure.FailedRequirements, requirement => requirement is StepUpRequirement);
    }

    [Fact]
    public async Task Policy_FreshLogin_Allows()
    {
        ServiceProvider services = Services();

        AuthorizationResult result = await services.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(User(level: "recent", authAgo: 30, permissions: [CANCEL]), PermissionExtensions.ToPolicyName(CANCEL));

        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task StaleLogin_Gets401WithLevelAndMaxAge()
    {
        (int status, JsonElement body, string authenticate) = await RespondAsync(User(level: "recent", authAgo: 900, permissions: [CANCEL]));

        Assert.Equal(401, status);
        JsonElement error = body.GetProperty("error");
        Assert.Equal("auth.step_up_required", error.GetProperty("messages")[0].GetProperty("code").GetString());
        Assert.Equal("AUTHENTICATION", error.GetProperty("type").GetString());
        Assert.Equal("recent", error.GetProperty("details").GetProperty("level").GetString());
        Assert.Equal(300, error.GetProperty("details").GetProperty("maxAgeSeconds").GetInt32());
        Assert.True(body.GetProperty("isError").GetBoolean());
        Assert.Contains("insufficient_user_authentication", authenticate, StringComparison.Ordinal);
        Assert.Contains("max_age=\"300\"", authenticate, StringComparison.Ordinal);
        Assert.DoesNotContain("acr_values", authenticate, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SecondFactorLevel_ReportsLevelAndAcrValues()
    {
        (int status, JsonElement body, string authenticate) = await RespondAsync(User(level: "second-factor", authAgo: 10, permissions: [CANCEL]));

        Assert.Equal(401, status);
        Assert.Equal("second-factor", body.GetProperty("error").GetProperty("details").GetProperty("level").GetString());
        Assert.Contains("acr_values=\"second-factor\"", authenticate, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StepUpAndMissingOtherPermission_StaysOrdinary403()
    {
        // Подтверждение не помогло бы: второго права всё равно нет.
        ServiceProvider services = Services();
        ClaimsPrincipal user = User(level: "recent", authAgo: 900, permissions: [CANCEL]);
        AuthorizationResult result = await services.GetRequiredService<IAuthorizationService>().AuthorizeAsync(user, PermissionExtensions.ToPolicyName(CANCEL));
        AuthorizationFailure failure = AuthorizationFailure.Failed([new StepUpRequirement(CANCEL), new PermissionRequirement("orders.refund")]);

        var context = new DefaultHttpContext { User = user, RequestServices = services };
        context.Response.Body = new MemoryStream();
        try
        {
            await services.GetRequiredService<IAuthorizationMiddlewareResultHandler>()
                .HandleAsync(_ => Task.CompletedTask, context, new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(), PolicyAuthorizationResult.Forbid(failure));
        }
        catch (InvalidOperationException)
        {
            // Обычный путь отказа (Forbid) без схемы аутентификации в тесте: главное — 401 step_up не записан.
        }

        Assert.False(result.Succeeded);
        Assert.Equal(0, context.Response.Body.Length);
        Assert.NotEqual(401, context.Response.StatusCode);
    }

    [Fact]
    public void Options_RejectZeroNegativeAndHuge()
    {
        var validator = new StepUpOptionsValidator();

        Assert.True(validator.Validate(null, new StepUpOptions()).Succeeded);
        Assert.True(validator.Validate(null, new StepUpOptions { RecentMinutes = 1 }).Succeeded);
        // 0 — бесконечный цикл подтверждения (любой вход уже «не свежий»): запрещён при старте.
        Assert.False(validator.Validate(null, new StepUpOptions { RecentMinutes = 0 }).Succeeded);
        Assert.False(validator.Validate(null, new StepUpOptions { RecentMinutes = -1 }).Succeeded);
        Assert.False(validator.Validate(null, new StepUpOptions { RecentMinutes = 24 * 60 + 1 }).Succeeded);
    }

    [Fact]
    public void CurrentUser_ReadsSecondFactorTime()
    {
        ClaimsPrincipal user = User(level: null, authAgo: 5, mfaAgo: 60);
        var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = user } };
        var current = new CurrentUser(http, Services().GetRequiredService<IPermissionResolver>());

        Assert.Equal(_now.AddSeconds(-60), current.SecondFactorAt);
    }

    private static StepUpDemand? Demand(ClaimsPrincipal user) => StepUp.DemandFor(user, CANCEL, _now, _fiveMinutes);

    private static ServiceProvider Services() =>
        new ServiceCollection()
            .AddLogging()
            .AddSingleton<TimeProvider>(new FixedTime(_now))
            .AddPlatformAuthorization()
            .AddPlatformPermissions()
            .BuildServiceProvider();

    // Ответ, который получит клиент: результат авторизации → обработчик результата.
    private static async Task<(int Status, JsonElement Body, string Authenticate)> RespondAsync(ClaimsPrincipal user)
    {
        ServiceProvider services = Services();
        AuthorizationResult result = await services.GetRequiredService<IAuthorizationService>().AuthorizeAsync(user, PermissionExtensions.ToPolicyName(CANCEL));
        Assert.False(result.Succeeded);

        var context = new DefaultHttpContext { User = user };
        context.Response.Body = new MemoryStream();
        await services.GetRequiredService<IAuthorizationMiddlewareResultHandler>()
            .HandleAsync(_ => Task.CompletedTask, context, new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(), PolicyAuthorizationResult.Forbid(result.Failure));

        context.Response.Body.Position = 0;
        using JsonDocument body = await JsonDocument.ParseAsync(context.Response.Body);
        return (context.Response.StatusCode, body.RootElement.Clone(), context.Response.Headers.WWWAuthenticate.ToString());
    }

    // level — уровень права CANCEL в claim step_up; authAgo/mfaAgo — сколько секунд назад вошли и подтвердили фактором.
    private static ClaimsPrincipal User(string? level, int? authAgo, int? mfaAgo = null, string[]? permissions = null, Claim? extra = null)
    {
        List<Claim> claims = [new(AuthClaims.SUBJECT, "user-1")];
        if (level is not null)
        {
            claims.Add(new Claim(AuthClaims.STEP_UP, JsonSerializer.Serialize(new Dictionary<string, string> { [CANCEL] = level }), "JSON"));
        }

        if (authAgo is { } auth)
        {
            claims.Add(new Claim(AuthClaims.AUTH_TIME, _now.AddSeconds(-auth).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        if (mfaAgo is { } mfa)
        {
            claims.Add(new Claim(AuthClaims.MFA_AT, _now.AddSeconds(-mfa).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        claims.AddRange((permissions ?? []).Select(permission => new Claim(AuthClaims.PERMISSIONS, permission)));
        if (extra is not null)
        {
            claims.Add(extra);
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test", AuthClaims.SUBJECT, AuthClaims.ROLE));
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
