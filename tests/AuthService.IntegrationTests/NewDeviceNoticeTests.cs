using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Core;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.NewDeviceNotices;
using AuthService.Core.Features.Retention;
using AuthService.Domain.Sessions;
using AuthService.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PlatformAuth;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// Уведомление о входе с нового устройства (17.2): вход через /auth/callback с разными браузерами — кому и когда уходит письмо, повтор на то же устройство,
/// выключение человеком, ограничение частоты, нет канала, сбой отправки (вход не ломается и не ждёт), проект выключил уведомления, журнал без персональных
/// данных; и настройка человека GET/PUT /me/notifications. С подставным сервером входа, Admin API, уведомлениями и устройствами в памяти.
/// </summary>
[Collection(LoginCallbackCollection.NAME)]
public sealed class NewDeviceNoticeTests
{
    private const string LOGIN_COOKIE = "auth_login";
    private const string EMAIL = "secret.person@example.test";
    private const string DEVICES_LINK = "https://id.example.test/account/devices";
    private const string MAC_CHROME = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36";
    private const string MAC_CHROME_UPDATED = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/150.0.0.0 Safari/537.36";
    private const string LINUX_FIREFOX = "Mozilla/5.0 (X11; Linux x86_64; rv:143.0) Gecko/20100101 Firefox/143.0";
    private const string IPHONE_SAFARI = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_6 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.6 Mobile/15E148 Safari/604.1";
    private const string WINDOWS_EDGE = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36 Edg/141.0.0.0";

    private readonly AuthServiceWebFactory _factory;
    private readonly FakeIdentityAdmin _keycloak;
    private int _sequence;

    public NewDeviceNoticeTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        _keycloak = factory.IdentityAdmin;
        factory.IdentityProvider.Reset();
        factory.LoginDevices.Reset();
        factory.Notices.Reset();
        _keycloak.Reset();
        _keycloak.Add(TestUser.Customer, [], email: EMAIL, emailVerified: true);
    }

    // ───────────────────────────── вход ─────────────────────────────

    [Fact]
    public async Task FirstLogin_NoNotice_DeviceRecorded()
    {
        await LoginAsync(MAC_CHROME);

        Assert.Empty(_factory.Notices.NewDevices);
        Assert.Single(_factory.LoginDevices.Devices);
    }

    [Fact]
    public async Task OtherBrowser_NoticeWithDeviceTimeAndDevicesLink_DeviceMarked()
    {
        await LoginAsync(MAC_CHROME);

        DateTimeOffset before = DateTimeOffset.UtcNow;
        await LoginAsync(LINUX_FIREFOX);

        (Guid userId, NewDeviceNotice notice) = Assert.Single(_factory.Notices.NewDevices);
        Assert.Equal(TestUser.Customer.Id, userId);
        Assert.Equal("Firefox · Linux", notice.Device);
        Assert.Equal(DEVICES_LINK, notice.Link);
        Assert.InRange(notice.At, before.AddSeconds(-1), DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.Null(notice.Place); // адреса у тестового сервера нет; подсеть со скрытыми частями — MaskedAddressTests
        Assert.Single(_factory.LoginDevices.Devices, device => device.NoticeSentAt is not null);
    }

    [Fact]
    public async Task SameBrowserAgain_OrNewerVersion_NoNotice()
    {
        await LoginAsync(MAC_CHROME);
        await LoginAsync(LINUX_FIREFOX);
        _factory.Notices.NewDevices.Clear();

        await LoginAsync(LINUX_FIREFOX);
        await LoginAsync(MAC_CHROME_UPDATED);

        Assert.Empty(_factory.Notices.NewDevices);
    }

    [Fact]
    public async Task ReturnToSameSession_AfterAccountAction_NoSecondNotice()
    {
        await LoginAsync(MAC_CHROME);
        await LoginAsync(LINUX_FIREFOX, sessionId: "s-ff");
        Assert.Single(_factory.Notices.NewDevices);

        await LoginAsync(LINUX_FIREFOX, sessionId: "s-ff"); // тот же sid: возврат после действия с аккаунтом

        Assert.Single(_factory.Notices.NewDevices);
    }

    [Fact]
    public async Task DisabledByUser_NoNotice_MetricCounted()
    {
        await LoginAsync(MAC_CHROME);
        await _keycloak.UpdateUserAsync(
            TestUser.Customer.Id,
            new UserChanges(null, new Dictionary<string, string?> { [UserAttributes.NEW_DEVICE_NOTICES] = UserAttributes.NEW_DEVICE_NOTICES_OFF }),
            CancellationToken.None);
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);

        await LoginAsync(LINUX_FIREFOX);

        Assert.Empty(_factory.Notices.NewDevices);
        Assert.True(metrics.Sum("new_device_notices", ("result", "disabled_by_user")) >= 1);
    }

    [Fact]
    public async Task EnabledAgain_NoticeComes()
    {
        await LoginAsync(MAC_CHROME);
        await _keycloak.UpdateUserAsync(
            TestUser.Customer.Id,
            new UserChanges(null, new Dictionary<string, string?> { [UserAttributes.NEW_DEVICE_NOTICES] = UserAttributes.NEW_DEVICE_NOTICES_OFF }),
            CancellationToken.None);
        await LoginAsync(LINUX_FIREFOX);
        await _keycloak.UpdateUserAsync(
            TestUser.Customer.Id,
            new UserChanges(null, new Dictionary<string, string?> { [UserAttributes.NEW_DEVICE_NOTICES] = null }),
            CancellationToken.None);

        await LoginAsync(IPHONE_SAFARI);

        Assert.Equal("Safari · iPhone", Assert.Single(_factory.Notices.NewDevices).Notice.Device);
    }

    [Fact]
    public async Task SendFailure_LoginStillCompletes_FailedMetric_LogWithoutPersonalData()
    {
        await LoginAsync(MAC_CHROME);
        _factory.Notices.Failure = IdentityProviderErrors.Unavailable();
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);

        HttpResponseMessage response = await LoginAsync(LINUX_FIREFOX);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.True(metrics.Sum("new_device_notices", ("result", "failed")) >= 1);
        Assert.Empty(_factory.Notices.NewDevices);
        AssertNoPersonalData();
    }

    [Fact]
    public async Task SlowSend_DoesNotDelayLogin()
    {
        await LoginAsync(MAC_CHROME);
        _factory.Notices.NewDeviceDelay = TimeSpan.FromSeconds(3);

        var clock = Stopwatch.StartNew();
        HttpResponseMessage response = await LoginAsync(LINUX_FIREFOX, waitForNotice: false);
        clock.Stop();

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"вход ждал письма: {clock.Elapsed}");
        await _factory.Services.GetRequiredService<NewDeviceNoticeDispatcher>().WhenIdleAsync();
        Assert.Single(_factory.Notices.NewDevices);
    }

    [Fact]
    public async Task DevicesUnavailable_LoginWorks_NoNotice()
    {
        _factory.LoginDevices.Broken = true;

        HttpResponseMessage response = await LoginAsync(LINUX_FIREFOX);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Empty(_factory.Notices.NewDevices);
    }

    [Fact]
    public async Task ProjectDisabled_ZeroPerDay_NoNotice()
    {
        using WebApplicationFactory<Program> off = _factory.WithWebHostBuilder(builder => builder.UseSetting("Notifications:NewDeviceMaxPerDay", "0"));
        _factory.LoginDevices.Add(TestUser.Customer, "s-old", MAC_CHROME);

        using HttpClient browser = off.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        _factory.IdentityProvider.TokenResult = FakeIdentityProvider.Tokens(_factory.CreateToken(TestUser.Customer, sessionId: "s-ff"), "refresh");
        HttpResponseMessage login = await browser.GetAsync(new Uri("/auth/login?return_to=/account/", UriKind.Relative));
        string cookie = login.Headers.GetValues("Set-Cookie").First(value => value.StartsWith(LOGIN_COOKIE, StringComparison.Ordinal)).Split(';')[0][(LOGIN_COOKIE.Length + 1)..];
        using var callback = new HttpRequestMessage(HttpMethod.Get, new Uri($"/auth/callback?code=c&state={_factory.IdentityProvider.LastAuthorization!.State}", UriKind.Relative));
        callback.Headers.Add("Cookie", $"{LOGIN_COOKIE}={cookie}");
        callback.Headers.UserAgent.ParseAdd(LINUX_FIREFOX);
        HttpResponseMessage response = await browser.SendAsync(callback);
        await off.Services.GetRequiredService<NewDeviceNoticeDispatcher>().WhenIdleAsync();

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Empty(_factory.Notices.NewDevices);
    }

    // ───────────────────────────── решение уведомителя ─────────────────────────────

    [Fact]
    public async Task Notifier_Throttled_AfterMaxPerDay_AndWindowSlides()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        _factory.LoginDevices.Add(TestUser.Customer, "s-0", MAC_CHROME, now.AddDays(-10));
        NewDeviceNotifier notifier = CreateNotifier(maxPerDay: 2);

        string[] results = new string[4];
        for (int i = 1; i <= 4; i++)
        {
            string agent = $"CustomClient{(char)('A' + i)}/1.0"; // у каждого свой отпечаток: браузер не узнан — отпечаток сам User-Agent без цифр версий
            _factory.LoginDevices.Add(TestUser.Customer, $"s-{i}", agent, now);
            results[i - 1] = await notifier.NotifyAsync(LoginOf($"s-{i}", agent, now), CancellationToken.None) ?? "(none)";
        }

        Assert.Equal(["sent", "sent", "throttled", "throttled"], results);
        Assert.Equal(2, _factory.Notices.NewDevices.Count);

        // Отметки ушли из окна «сутки» — снова можно.
        foreach (LoginDevice device in _factory.LoginDevices.Devices.Where(found => found.NoticeSentAt is not null))
        {
            device.MarkNoticeSent(now.AddHours(-25));
        }

        _factory.LoginDevices.Add(TestUser.Customer, "s-9", "CustomClientZ/1.0", now);
        Assert.Equal("sent", await notifier.NotifyAsync(LoginOf("s-9", "CustomClientZ/1.0", now), CancellationToken.None));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("budget")]
    public async Task Notifier_PluginHasNoWhereToSend_NoChannel(string outcome)
    {
        _factory.LoginDevices.Add(TestUser.Customer, "s-0", MAC_CHROME, DateTimeOffset.UtcNow.AddDays(-1));
        _factory.Notices.NewDeviceOutcome = outcome;

        string? result = await CreateNotifier().NotifyAsync(LoginOf("s-1", LINUX_FIREFOX, DateTimeOffset.UtcNow), CancellationToken.None);

        Assert.Equal("no_channel", result);
        Assert.Single(_factory.Notices.NewDevices); // спросили плагин; ничего не отправлено — отметки нет
        Assert.DoesNotContain(_factory.LoginDevices.Devices, device => device.NoticeSentAt is not null);
    }

    [Fact]
    public async Task Notifier_NoVerifiedEmailAndNoPhone_NoChannel_PluginNotCalled()
    {
        _keycloak.SetEmailVerified(TestUser.Customer, false);
        await _keycloak.UpdateUserAsync(
            TestUser.Customer.Id, new UserChanges(null, new Dictionary<string, string?> { ["phone"] = null }), CancellationToken.None);
        _factory.LoginDevices.Add(TestUser.Customer, "s-0", MAC_CHROME, DateTimeOffset.UtcNow.AddDays(-1));

        string? result = await CreateNotifier().NotifyAsync(LoginOf("s-1", LINUX_FIREFOX, DateTimeOffset.UtcNow), CancellationToken.None);

        Assert.Equal("no_channel", result);
        Assert.Empty(_factory.Notices.NewDevices);
    }

    [Fact]
    public async Task Notifier_NoVerifiedEmail_PhoneThere_AsksPluginForSms()
    {
        _keycloak.SetEmailVerified(TestUser.Customer, false);
        _factory.Notices.NewDeviceOutcome = "sms";
        _factory.LoginDevices.Add(TestUser.Customer, "s-0", MAC_CHROME, DateTimeOffset.UtcNow.AddDays(-1));
        _factory.LoginDevices.Add(TestUser.Customer, "s-1", LINUX_FIREFOX, DateTimeOffset.UtcNow);

        string? result = await CreateNotifier().NotifyAsync(LoginOf("s-1", LINUX_FIREFOX, DateTimeOffset.UtcNow), CancellationToken.None);

        Assert.Equal("sent", result);
        Assert.Single(_factory.LoginDevices.Devices, device => device.NoticeSentAt is not null);
    }

    [Fact]
    public async Task Notifier_UserNotRead_Failed()
    {
        _keycloak.Reset(); // пользователя в Keycloak нет
        _factory.LoginDevices.Add(TestUser.Customer, "s-0", MAC_CHROME, DateTimeOffset.UtcNow.AddDays(-1));

        string? result = await CreateNotifier().NotifyAsync(LoginOf("s-1", LINUX_FIREFOX, DateTimeOffset.UtcNow), CancellationToken.None);

        Assert.Equal("failed", result);
    }

    [Fact]
    public async Task Notifier_OldDevicesOutsideWindow_DoNotCount_FirstLoginAgain()
    {
        // Вход был 200 дней назад — окно хранения 180 дней, окно пустое; аккаунт только что создан — это первый вход (регистрация).
        _factory.LoginDevices.Add(TestUser.Customer, "s-0", MAC_CHROME, DateTimeOffset.UtcNow.AddDays(-200));

        string? result = await CreateNotifier().NotifyAsync(LoginOf("s-1", LINUX_FIREFOX, DateTimeOffset.UtcNow), CancellationToken.None);

        Assert.Null(result);
        Assert.Empty(_factory.Notices.NewDevices);
    }

    [Fact]
    public async Task Notifier_OtherUsersDevices_DoNotCount()
    {
        _factory.LoginDevices.Add(TestUser.AdminInAdminMode, "s-adm", MAC_CHROME, DateTimeOffset.UtcNow.AddDays(-1));

        string? result = await CreateNotifier().NotifyAsync(LoginOf("s-1", LINUX_FIREFOX, DateTimeOffset.UtcNow), CancellationToken.None);

        Assert.Null(result); // у самого человека устройств нет — это его первый вход
    }

    [Fact]
    public void IsNew_Rules()
    {
        Assert.False(NewDeviceNotifier.IsNew([], LINUX_FIREFOX)); // первый вход
        Assert.False(NewDeviceNotifier.IsNew([MAC_CHROME], MAC_CHROME_UPDATED)); // та же пара браузер и система
        Assert.True(NewDeviceNotifier.IsNew([MAC_CHROME], LINUX_FIREFOX));
        Assert.True(NewDeviceNotifier.IsNew([MAC_CHROME], IPHONE_SAFARI));
        Assert.True(NewDeviceNotifier.IsNew([MAC_CHROME], WINDOWS_EDGE)); // Edge представляется Chrome, но распознаётся Edge · Windows
        Assert.False(NewDeviceNotifier.IsNew([MAC_CHROME, LINUX_FIREFOX], LINUX_FIREFOX));
        Assert.False(NewDeviceNotifier.IsNew([null], null)); // оба без User-Agent
        Assert.True(NewDeviceNotifier.IsNew([MAC_CHROME], null)); // без User-Agent — отпечаток пустой, раньше такого не было
        Assert.False(NewDeviceNotifier.IsNew(["CustomClient/1"], "customclient/1")); // не браузер: сам User-Agent, без учёта регистра
        Assert.False(NewDeviceNotifier.IsNew(["curl/8.5.0"], "curl/8.6.1")); // не браузер: версии цифрами не считаются
        Assert.True(NewDeviceNotifier.IsNew(["curl/8.5.0"], "wget/1.21"));
    }

    // ───────────────────────────── «дремлющий» аккаунт ─────────────────────────────

    [Fact]
    public async Task Notifier_EmptyWindow_AccountCreatedLongAgo_IsDormant_NoticeSent()
    {
        // Окно устройств очищено (Retention), а аккаунт создан давно: любой вход — с нового устройства, а не «первый».
        _keycloak.SetCreatedAt(TestUser.Customer, DateTimeOffset.UtcNow.AddDays(-400));
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);

        string? result = await CreateNotifier().NotifyAsync(LoginOf("s-1", LINUX_FIREFOX, DateTimeOffset.UtcNow), CancellationToken.None);

        Assert.Equal("sent", result);
        Assert.Single(_factory.Notices.NewDevices);
        Assert.True(metrics.Sum("new_device_notices", ("result", "sent")) >= 1);
    }

    [Fact]
    public async Task Notifier_EmptyWindow_AccountJustCreated_FirstLogin_NoNotice()
    {
        _keycloak.SetCreatedAt(TestUser.Customer, DateTimeOffset.UtcNow.AddMinutes(-10)); // моложе часа

        string? result = await CreateNotifier().NotifyAsync(LoginOf("s-1", LINUX_FIREFOX, DateTimeOffset.UtcNow), CancellationToken.None);

        Assert.Null(result);
        Assert.Empty(_factory.Notices.NewDevices);
    }

    [Fact]
    public async Task Notifier_EmptyWindow_GraceHoursFromSettings()
    {
        _keycloak.SetCreatedAt(TestUser.Customer, DateTimeOffset.UtcNow.AddHours(-3));

        Assert.Equal("sent", await CreateNotifier(graceHours: 1).NotifyAsync(LoginOf("s-1", LINUX_FIREFOX, DateTimeOffset.UtcNow), CancellationToken.None));
        Assert.Null(await CreateNotifier(graceHours: 24).NotifyAsync(LoginOf("s-2", LINUX_FIREFOX, DateTimeOffset.UtcNow), CancellationToken.None));
    }

    [Fact]
    public async Task Notifier_EmptyWindow_UserNotRead_Failed()
    {
        _keycloak.Reset();

        Assert.Equal("failed", await CreateNotifier().NotifyAsync(LoginOf("s-1", LINUX_FIREFOX, DateTimeOffset.UtcNow), CancellationToken.None));
    }

    // ───────────────────────────── ссылка из конфигурации, а не из Host ─────────────────────────────

    [Fact]
    public async Task Link_SpoofedHost_NeverInNotice_ConfiguredBaseUsed()
    {
        await LoginAsync(MAC_CHROME);

        await LoginAsync(LINUX_FIREFOX, host: "evil.example");

        NewDeviceNotice notice = Assert.Single(_factory.Notices.NewDevices).Notice;
        Assert.Equal(DEVICES_LINK, notice.Link);
        Assert.DoesNotContain("evil.example", notice.Link, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Link_NoConfiguredBase_HostFromAllowedOrigins_Used_OtherHostMeansNoLink()
    {
        using WebApplicationFactory<Program> unconfigured = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Notifications:PublicBaseUrl", string.Empty);
            builder.UseSetting("ReturnUrls:AllowedOrigins:0", "http://allowed.example.test");
        });
        var dispatcher = unconfigured.Services.GetRequiredService<NewDeviceNoticeDispatcher>();

        Assert.Equal("http://allowed.example.test/account/devices", dispatcher.DevicesLink(RequestFor("http", "allowed.example.test")));
        Assert.Null(dispatcher.DevicesLink(RequestFor("http", "evil.example")));
        Assert.Null(dispatcher.DevicesLink(RequestFor("https", "allowed.example.test"))); // схема другая — другой origin
    }

    [Fact]
    public async Task Link_Missing_NoticeStillSent_WithoutLink()
    {
        using WebApplicationFactory<Program> unconfigured = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Notifications:PublicBaseUrl", string.Empty);
            builder.UseSetting("ReturnUrls:AllowedOrigins:0", "http://allowed.example.test");
        });
        _factory.LoginDevices.Add(TestUser.Customer, "s-old", MAC_CHROME);
        _factory.IdentityProvider.TokenResult = FakeIdentityProvider.Tokens(_factory.CreateToken(TestUser.Customer, sessionId: "s-ff"), "refresh");
        using HttpClient browser = unconfigured.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

        HttpResponseMessage login = await browser.GetAsync(new Uri("/auth/login?return_to=/account/", UriKind.Relative));
        string cookie = login.Headers.GetValues("Set-Cookie").First(value => value.StartsWith(LOGIN_COOKIE, StringComparison.Ordinal)).Split(';')[0][(LOGIN_COOKIE.Length + 1)..];
        using var callback = new HttpRequestMessage(HttpMethod.Get, new Uri($"/auth/callback?code=c&state={_factory.IdentityProvider.LastAuthorization!.State}", UriKind.Relative));
        callback.Headers.Add("Cookie", $"{LOGIN_COOKIE}={cookie}");
        callback.Headers.UserAgent.ParseAdd(LINUX_FIREFOX);
        callback.Headers.Host = "evil.example";
        await browser.SendAsync(callback);
        await unconfigured.Services.GetRequiredService<NewDeviceNoticeDispatcher>().WhenIdleAsync();

        Assert.Null(Assert.Single(_factory.Notices.NewDevices).Notice.Link);
    }

    private static Microsoft.AspNetCore.Http.HttpRequest RequestFor(string scheme, string host)
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Request.Scheme = scheme;
        context.Request.Host = new Microsoft.AspNetCore.Http.HostString(host);
        return context.Request;
    }

    // ───────────────────────────── настройка человека ─────────────────────────────

    [Fact]
    public async Task Settings_Default_On_AndAvailable()
    {
        JsonElement result = await ResultAsync(await GetAsync());

        Assert.True(result.GetProperty("newDevice").GetBoolean());
        Assert.True(result.GetProperty("newDeviceAvailable").GetBoolean());
    }

    [Fact]
    public async Task Settings_TurnOff_WritesAttribute_ThenTurnOn_RemovesIt()
    {
        JsonElement off = await ResultAsync(await PutAsync(new { newDevice = false }));
        Assert.False(off.GetProperty("newDevice").GetBoolean());
        Assert.Equal((TestUser.Customer.Id, UserAttributes.NEW_DEVICE_NOTICES, (string?)"off"), Assert.Single(_keycloak.AttributeChanges));
        Assert.False((await ResultAsync(await GetAsync())).GetProperty("newDevice").GetBoolean());

        JsonElement on = await ResultAsync(await PutAsync(new { newDevice = true }));
        Assert.True(on.GetProperty("newDevice").GetBoolean());
        Assert.Equal((TestUser.Customer.Id, UserAttributes.NEW_DEVICE_NOTICES, (string?)null), _keycloak.AttributeChanges[^1]);
    }

    [Fact]
    public async Task Settings_TurnOff_PersonIsTold_TurnOnAndSameValueAreNot()
    {
        await ResultAsync(await PutAsync(new { newDevice = true })); // уже включено — настройка не меняется
        Assert.Empty(_factory.Notices.NoticesOff);

        await ResultAsync(await PutAsync(new { newDevice = false }));
        Assert.Equal(TestUser.Customer.Id, Assert.Single(_factory.Notices.NoticesOff));

        await ResultAsync(await PutAsync(new { newDevice = false })); // повтор — снова не меняется
        await ResultAsync(await PutAsync(new { newDevice = true }));
        Assert.Single(_factory.Notices.NoticesOff);
    }

    [Fact]
    public async Task Settings_TurnOff_NoticeFailure_SettingStillSaved()
    {
        _factory.Notices.Failure = IdentityProviderErrors.Unavailable();

        JsonElement off = await ResultAsync(await PutAsync(new { newDevice = false }));

        Assert.False(off.GetProperty("newDevice").GetBoolean());
        Assert.Equal((TestUser.Customer.Id, UserAttributes.NEW_DEVICE_NOTICES, (string?)"off"), Assert.Single(_keycloak.AttributeChanges));
        Assert.Empty(_factory.Notices.NoticesOff);
    }

    [Fact]
    public async Task Settings_TurnOff_OldLogin_NoNotice()
    {
        await AssertErrorAsync(await PutAsync(new { newDevice = false }, loggedInAgo: TimeSpan.FromMinutes(10)), HttpStatusCode.Forbidden, "auth.reauthentication_required");

        Assert.Empty(_factory.Notices.NoticesOff);
    }

    [Fact]
    public async Task Settings_SameValue_NoWrite()
    {
        await ResultAsync(await PutAsync(new { newDevice = true }));

        Assert.Empty(_keycloak.AttributeChanges);
    }

    [Fact]
    public async Task Settings_TurnOff_OldLogin_ReauthenticationRequired_ButTurnOnAllowed()
    {
        await AssertErrorAsync(await PutAsync(new { newDevice = false }, loggedInAgo: TimeSpan.FromMinutes(10)), HttpStatusCode.Forbidden, "auth.reauthentication_required");
        Assert.Empty(_keycloak.AttributeChanges);

        await _keycloak.UpdateUserAsync(
            TestUser.Customer.Id,
            new UserChanges(null, new Dictionary<string, string?> { [UserAttributes.NEW_DEVICE_NOTICES] = "off" }),
            CancellationToken.None);
        Assert.True((await ResultAsync(await PutAsync(new { newDevice = true }, loggedInAgo: TimeSpan.FromHours(3)))).GetProperty("newDevice").GetBoolean());
    }

    [Fact]
    public async Task Settings_WithoutValue_ValidationError()
    {
        await AssertErrorAsync(await PutAsync(new { }), HttpStatusCode.BadRequest, "value.is.required");
    }

    [Fact]
    public async Task Settings_Anonymous_Unauthorized()
    {
        using HttpClient anonymous = _factory.CreateClient();

        using HttpResponseMessage response = await anonymous.GetAsync(new Uri("/me/notifications", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Settings_ProjectDisabled_NotAvailable()
    {
        using WebApplicationFactory<Program> off = _factory.WithWebHostBuilder(builder => builder.UseSetting("Notifications:NewDeviceMaxPerDay", "0"));
        using HttpClient client = off.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _factory.CreateToken(TestUser.Customer));

        JsonElement result = await ResultAsync(await client.GetAsync(new Uri("/me/notifications", UriKind.Relative)));

        Assert.True(result.GetProperty("newDevice").GetBoolean());
        Assert.False(result.GetProperty("newDeviceAvailable").GetBoolean());
    }

    [Fact]
    public async Task DataExport_ContainsSetting()
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.Customer, DateTimeOffset.UtcNow, "s-current");
        _keycloak.AddSession(TestUser.Customer, "s-current", "sandbox-bff");
        JsonElement on = await ResultOrFileAsync(await client.GetAsync(new Uri("/me/data-export", UriKind.Relative)));
        Assert.True(on.GetProperty("profile").GetProperty("newDeviceNotices").GetBoolean());

        await _keycloak.UpdateUserAsync(
            TestUser.Customer.Id,
            new UserChanges(null, new Dictionary<string, string?> { [UserAttributes.NEW_DEVICE_NOTICES] = "off" }),
            CancellationToken.None);
        JsonElement off = await ResultOrFileAsync(await client.GetAsync(new Uri("/me/data-export", UriKind.Relative)));
        Assert.False(off.GetProperty("profile").GetProperty("newDeviceNotices").GetBoolean());
    }

    // ───────────────────────────── помощники ─────────────────────────────

    private NewDeviceNotifier CreateNotifier(int maxPerDay = 5, int graceHours = 1) =>
        new(
            _factory.LoginDevices,
            _keycloak,
            _factory.Notices,
            Options.Create(new NewDeviceNoticeOptions { NewDeviceMaxPerDay = maxPerDay, FirstLoginGraceHours = graceHours }),
            Options.Create(new RetentionOptions()),
            TimeProvider.System,
            NullLogger<NewDeviceNotifier>.Instance);

    private static NewDeviceLogin LoginOf(string sessionId, string userAgent, DateTimeOffset at) =>
        new(TestUser.Customer.Id, sessionId, userAgent, "203.0.*.*", at, DEVICES_LINK);

    // Полный вход браузером с этим User-Agent; waitForNotice — дождаться фоновой проверки.
    private async Task<HttpResponseMessage> LoginAsync(string userAgent, string? sessionId = null, bool waitForNotice = true, string? host = null)
    {
        _factory.IdentityProvider.TokenResult = FakeIdentityProvider.Tokens(
            _factory.CreateToken(TestUser.Customer, sessionId: sessionId ?? $"s-{++_sequence}"), "refresh-1");
        using HttpClient browser = _factory.CreateBrowserClient();
        HttpResponseMessage login = await browser.GetAsync(new Uri("/auth/login?return_to=/account/", UriKind.Relative));
        string cookie = login.Headers.GetValues("Set-Cookie").First(value => value.StartsWith(LOGIN_COOKIE, StringComparison.Ordinal)).Split(';')[0][(LOGIN_COOKIE.Length + 1)..];
        using var callback = new HttpRequestMessage(HttpMethod.Get, new Uri($"/auth/callback?code=c&state={_factory.IdentityProvider.LastAuthorization!.State}", UriKind.Relative));
        callback.Headers.Add("Cookie", $"{LOGIN_COOKIE}={cookie}");
        callback.Headers.UserAgent.ParseAdd(userAgent);
        if (host is not null)
        {
            callback.Headers.Host = host;
        }

        HttpResponseMessage response = await browser.SendAsync(callback);
        if (waitForNotice)
        {
            await _factory.Services.GetRequiredService<NewDeviceNoticeDispatcher>().WhenIdleAsync();
        }

        return response;
    }

    private void AssertNoPersonalData()
    {
        foreach (CapturingLoggerProvider.LogEntry entry in _factory.Logs.Entries)
        {
            Assert.DoesNotContain(EMAIL, entry.Everything, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(TestUser.Customer.Phone, entry.Everything, StringComparison.Ordinal);
            Assert.DoesNotContain(TestUser.Customer.Phone.TrimStart('+'), entry.Everything, StringComparison.Ordinal);
        }

        Assert.Contains(_factory.Logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Category.Contains("NewDevice", StringComparison.Ordinal));
    }

    private async Task<HttpResponseMessage> GetAsync()
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.Customer, DateTimeOffset.UtcNow, "s-current");
        return await client.GetAsync(new Uri("/me/notifications", UriKind.Relative));
    }

    private async Task<HttpResponseMessage> PutAsync(object body, TimeSpan? loggedInAgo = null)
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.Customer, DateTimeOffset.UtcNow - (loggedInAgo ?? TimeSpan.Zero), "s-current");
        return await client.PutAsJsonAsync("/me/notifications", body);
    }

    private static async Task<JsonElement> ResultAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("result").Clone();
    }

    // Выгрузка отдаётся файлом без обёртки result.
    private static async Task<JsonElement> ResultOrFileAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.TryGetProperty("result", out JsonElement result) ? result.Clone() : body.RootElement.Clone();
    }

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, body.RootElement.GetProperty("error").GetProperty("messages")[0].GetProperty("code").GetString());
    }
}
