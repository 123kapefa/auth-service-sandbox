using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Core;
using AuthService.Core.Features.FirstSetup;
using AuthService.Domain.FirstSetup;
using AuthService.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// 16.1.1, шаг 4: первичная настройка по HTTP. Страница /setup/ и вход ведут на настройку, пока она открыта; закрытая настройка — 404 везде; верный код создаёт
/// админа (дальше вход обычный, экран закрыт навсегда); отказы по коду одинаковы; страница отдаётся со строгой CSP и без кэша; отправка формы ограничена по IP.
/// </summary>
public sealed class FirstSetupEndpointsTests : IClassFixture<AuthServiceWebFactory>
{
    private const string PASSWORD = "Correct-Horse-Battery-9";

    private readonly AuthServiceWebFactory _factory;
    private string _code = string.Empty;

    public FirstSetupEndpointsTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        _factory.IdentityAdmin.Reset();
        _factory.IdentityAdmin.SeedAppRoles();
        _factory.FirstSetup.Reset();
        _factory.SecondFactor.Reset();
        _factory.AuditLog.Reset();
        ForgetOpenState();
    }

    [Fact]
    public async Task Closed_EverythingIs404_Login_GoesOnToKeycloak()
    {
        using HttpClient client = Browser();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri("/setup/", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri("/setup", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri("/auth/first-setup", UriKind.Relative))).StatusCode);
        HttpResponseMessage post = await Post(client, new { code = "ABCDE-FGHJK", email = "o@example.com", password = PASSWORD });
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
        Assert.Equal("first_setup.closed", await ErrorCodeAsync(post));
        HttpResponseMessage login = await client.GetAsync(new Uri("/auth/login?return_to=/me/", UriKind.Relative));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.DoesNotContain("/setup", login.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Open_PageIsServed_WithStrictPolicy_NoCache_AndLoginGoesToTheSetup()
    {
        await IssueAsync();
        using HttpClient client = Browser();

        HttpResponseMessage page = await client.GetAsync(new Uri("/setup/", UriKind.Relative));
        HttpResponseMessage state = await client.GetAsync(new Uri("/auth/first-setup", UriKind.Relative));
        HttpResponseMessage login = await client.GetAsync(new Uri("/auth/login?return_to=/me/", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.StartsWith("text/html", page.Content.Headers.ContentType!.ToString(), StringComparison.Ordinal);
        string html = await page.Content.ReadAsStringAsync();
        Assert.Contains("Первичная настройка", html, StringComparison.Ordinal);
        Assert.Contains("/setup/setup.js", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal); // только внешний файл: CSP не пускает встроенные скрипты
        string policy = string.Join(' ', page.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("script-src 'self';", policy, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", policy, StringComparison.Ordinal);
        Assert.Equal("no-store", page.Headers.CacheControl!.ToString());
        Assert.Equal(HttpStatusCode.OK, state.StatusCode);
        Assert.Equal("no-store", state.Headers.CacheControl!.ToString());
        Assert.Equal("/setup/", login.Headers.Location!.ToString());
    }

    [Fact]
    public async Task AdminCreatedByAScriptAfterStart_ClosesTheSetup_LoginIsNotRedirected()
    {
        await IssueAsync(); // код выпущен при старте, настройка в базе открыта
        _factory.IdentityAdmin.Add(new TestUser("админ", Guid.NewGuid(), "+79990000444", ["customer", "admin"], "admin"), ["admin"]); // add-admin.py
        using HttpClient client = Browser();

        HttpResponseMessage login = await client.GetAsync(new Uri("/auth/login?return_to=/me/", UriKind.Relative));

        Assert.DoesNotContain("/setup", login.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri("/setup/", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri("/auth/first-setup", UriKind.Relative))).StatusCode);
        Assert.True(_factory.FirstSetup.IsClosed); // и в базе закрыта навсегда: код больше не примется
    }

    [Fact]
    public async Task KeycloakDown_WhileOpen_LoginStillGoesOn_AndTheSetupDoesNotShow()
    {
        await IssueAsync();
        _factory.IdentityAdmin.RoleUsersUnavailable = true;
        using HttpClient client = Browser();

        HttpResponseMessage login = await client.GetAsync(new Uri("/auth/login?return_to=/me/", UriKind.Relative));

        Assert.DoesNotContain("/setup", login.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri("/setup/", UriKind.Relative))).StatusCode);
        Assert.False(_factory.FirstSetup.IsClosed); // сбой не закрывает настройку: как только Keycloak ответит, она снова видна
    }

    [Fact]
    public async Task DatabaseDown_LoginStillGoesToKeycloak_NotA500()
    {
        _factory.FirstSetup.ThrowOnRead = true;
        using HttpClient client = Browser();

        HttpResponseMessage login = await client.GetAsync(new Uri("/auth/login?return_to=/me/", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.DoesNotContain("/setup", login.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task StaticFiles_AreServed_AndTheHtmlIsNotAFile()
    {
        using HttpClient client = Browser(); // настройка закрыта: файлы всё равно есть, они ничего не раскрывают

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri("/setup/setup.js", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri("/setup/setup.css", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri("/setup/page.html", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri("/setup/index.html", UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task RightCode_CreatesTheAdmin_ThenEverythingIsClosedForGood()
    {
        await IssueAsync();
        using HttpClient client = Browser();

        HttpResponseMessage created = await Post(client, new { code = _code, email = "Owner@Example.com", phone = (string?)null, password = PASSWORD, protectOwner = true });

        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        JsonElement result = await ResultAsync(created);
        Assert.Equal("owner@example.com", result.GetProperty("login").GetString());
        Assert.True(result.GetProperty("ownerProtected").GetBoolean());
        Assert.True(_factory.SecondFactor.Current.Enabled);
        // Дальше — как на настроенной установке: страница и состояние 404, вход идёт к Keycloak, повтор того же кода не создаёт второго админа.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri("/setup/", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(new Uri("/auth/first-setup", UriKind.Relative))).StatusCode);
        HttpResponseMessage again = await Post(client, new { code = _code, email = "second@example.com", password = PASSWORD });
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        HttpResponseMessage login = await client.GetAsync(new Uri("/auth/login?return_to=/me/", UriKind.Relative));
        Assert.DoesNotContain("/setup", login.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WrongCode_Is403_AndLooksTheSameEveryTime_NothingIsCreated()
    {
        await IssueAsync();
        using HttpClient client = Browser();

        HttpResponseMessage wrong = await Post(client, new { code = FirstSetupState.NewCode(), email = "o@example.com", password = PASSWORD });

        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        Assert.Equal("first_setup.code_rejected", await ErrorCodeAsync(wrong));
        Assert.False(_factory.SecondFactor.Current.Enabled);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri("/auth/first-setup", UriKind.Relative))).StatusCode); // настройка по-прежнему открыта
    }

    [Fact]
    public async Task BadForm_Is400_WithTheFieldName()
    {
        await IssueAsync();
        using HttpClient client = Browser();

        HttpResponseMessage response = await Post(client, new { code = _code, email = "not-an-email", password = "short" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        string[] fields = [.. body.RootElement.GetProperty("error").GetProperty("messages").EnumerateArray().Select(message => message.GetProperty("invalidField").GetString()!)];
        Assert.Contains("email", fields, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("password", fields, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Metrics_CountOutcomes_WithoutAnySecret()
    {
        await IssueAsync();
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);
        using HttpClient client = Browser();

        await Post(client, new { code = FirstSetupState.NewCode(), email = "o@example.com", password = PASSWORD });
        await Post(client, new { code = _code, email = "o@example.com", password = PASSWORD });

        Assert.Equal(1, metrics.Sum("first_setup", ("result", "code_rejected")));
        Assert.Equal(1, metrics.Sum("first_setup", ("result", "created")));
    }

    [Fact]
    public async Task Submit_IsLimitedPerIp_ButTheStateAndOtherAddressesAreNot()
    {
        await IssueAsync();
        using WebApplicationFactory<Program> limited = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:Enabled", "true");
            builder.UseSetting("RateLimiting:FirstSetup:PermitLimit", "3");
            builder.UseSetting("RateLimiting:FirstSetup:WindowSeconds", "3600");
        });
        using HttpClient client = limited.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await Post(client, new { code = FirstSetupState.NewCode(), email = "o@example.com", password = PASSWORD })).StatusCode);
        }

        HttpResponseMessage rejected = await Post(client, new { code = _code, email = "o@example.com", password = PASSWORD });

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode); // даже верный код с этого адреса — после лимита
        Assert.NotEmpty(rejected.Headers.GetValues("Retry-After"));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri("/auth/first-setup", UriKind.Relative))).StatusCode); // чтение состояния не ограничено этим лимитом
    }

    private async Task IssueAsync()
    {
        _code = FirstSetupState.NewCode();
        await _factory.FirstSetup.IssueAsync(FirstSetupState.Hash(_code), DateTimeOffset.UtcNow, TimeSpan.FromHours(24), CancellationToken.None);
        ForgetOpenState();
    }

    // Вход помнит «настройка открыта» 5 секунд; тест выпускает код в обход запуска сервиса, поэтому сбрасывает память сам (как запуск при старте).
    private void ForgetOpenState() => _factory.Services.GetRequiredService<IMemoryCache>().Remove(FirstSetupGate.OPEN_CACHE_KEY);

    private HttpClient Browser() => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static Task<HttpResponseMessage> Post(HttpClient client, object body) => client.PostAsJsonAsync(new Uri("/auth/first-setup", UriKind.Relative), body);

    private static async Task<JsonElement> ResultAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("result").Clone();
    }

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("error").GetProperty("messages")[0].GetProperty("code").GetString();
    }
}
