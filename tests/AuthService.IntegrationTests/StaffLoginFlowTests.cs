using System.Net;
using System.Text.Json;
using AuthService.Core.Abstractions;
using AuthService.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using PlatformAuth;
using PlatformAuth.Csrf;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// 19.4, ADR 0039: проект со входом сотрудников (Installation:StaffLogin). Вход из админки ведёт сразу в staff, остальные входы — на обычную страницу;
/// ID-токен кладётся в cookie только в этом режиме; «Выйти» отдаёт адрес выхода на сервере входа (он завершает и вход сотрудников), а без ID-токена и в обычном
/// проекте — прежний выход по refresh-токену.
/// </summary>
[Collection(LoginCallbackCollection.NAME)]
public sealed class StaffLoginFlowTests
{
    private const string LOGIN_COOKIE = "auth_login";

    private readonly AuthServiceWebFactory _factory;
    private readonly FakeIdentityProvider _keycloak;

    public StaffLoginFlowTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        _keycloak = factory.IdentityProvider;
        _keycloak.Reset();
        factory.LoginDevices.Reset();
    }

    private HttpClient StaffBrowser() =>
        _factory.WithWebHostBuilder(builder => builder.UseSetting("Installation:StaffLogin", "true"))
            .CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    [Theory]
    [InlineData("/admin/", "staff")]
    [InlineData("/admin", "staff")]
    [InlineData("/admin/users/1?x=1", "staff")]
    [InlineData("/me/", null)]
    [InlineData("/account/", null)]
    [InlineData("/administrator", null)]
    [InlineData("//admin", null)]
    public async Task Login_HintsStaffOnlyForAdminReturn(string returnTo, string? hint)
    {
        using HttpClient browser = StaffBrowser();

        HttpResponseMessage response = await browser.GetAsync(new Uri($"/auth/login?return_to={Uri.EscapeDataString(returnTo)}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(hint, _keycloak.LastIdpHint);
    }

    [Fact]
    public async Task Login_AdminReauth_AlsoGoesThroughStaff()
    {
        using HttpClient browser = StaffBrowser();

        await browser.GetAsync(new Uri("/auth/login?return_to=/admin/&reauth=true", UriKind.Relative));

        Assert.Equal("staff", _keycloak.LastIdpHint);
    }

    [Fact]
    public async Task Login_WithoutStaffLoginSetting_NeverHints()
    {
        using HttpClient browser = _factory.CreateBrowserClient();

        await browser.GetAsync(new Uri("/auth/login?return_to=/admin/", UriKind.Relative));

        Assert.Null(_keycloak.LastIdpHint);
    }

    [Fact]
    public async Task Callback_StoresIdTokenCookie_OnlyWhenStaffLogin()
    {
        TokenSet withId = FakeIdentityProvider.Tokens("access-1", "refresh-1") with { IdToken = "id-1" };

        _keycloak.TokenResult = withId;
        using (HttpClient browser = StaffBrowser())
        {
            HttpResponseMessage response = await CallbackAsync(browser);
            Assert.Equal("id-1", Assert.Single(Cookies(response), cookie => cookie.Name == AuthCookies.ID_TOKEN).Value.ToString());
        }

        using HttpClient plain = _factory.CreateBrowserClient();
        HttpResponseMessage plainResponse = await CallbackAsync(plain);
        Assert.DoesNotContain(Cookies(plainResponse), cookie => cookie.Name == AuthCookies.ID_TOKEN);
    }

    [Fact]
    public async Task Callback_OfAnOrdinaryLogin_DoesNotStoreIdToken_SoLogoutInTheAccountStaysDirect()
    {
        _keycloak.TokenResult = FakeIdentityProvider.Tokens("access-1", "refresh-1") with { IdToken = "id-1" };
        using HttpClient browser = StaffBrowser();

        HttpResponseMessage response = await CallbackAsync(browser, returnTo: "/account/");

        Assert.DoesNotContain(Cookies(response), cookie => cookie.Name == AuthCookies.ID_TOKEN);
    }

    [Fact]
    public async Task Logout_WithIdToken_ReturnsBrowserLogoutUrl_AndDoesNotEndSessionDirectly()
    {
        using HttpClient browser = StaffBrowser();

        HttpResponseMessage response = await LogoutAsync(browser, refresh: "refresh-1", idToken: "id-1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        string redirect = body.RootElement.GetProperty("result").GetProperty("redirectTo").GetString()!;
        Assert.StartsWith("http://keycloak.test/logout?", redirect, StringComparison.Ordinal);
        Assert.Equal("id-1", QueryHelpers.ParseQuery(new Uri(redirect).Query)["id_token_hint"]);
        Assert.Equal("http://localhost/", QueryHelpers.ParseQuery(new Uri(redirect).Query)["post_logout_redirect_uri"]);
        Assert.Empty(_keycloak.Logouts); // сессию проекта завершает Keycloak по переходу браузера, иначе до входа сотрудников выход не дошёл бы
        Assert.Contains(Cookies(response), cookie => cookie.Name == AuthCookies.ID_TOKEN && cookie.Expires < DateTimeOffset.UtcNow);
        Assert.Contains(Cookies(response), cookie => cookie.Name == AuthCookies.REFRESH_TOKEN && cookie.Expires < DateTimeOffset.UtcNow);
    }

    // 8а репетиции 20.12: выход из админки возвращает в админку, а она — во вход сотрудников; чужой или абсолютный адрес — на корень.
    [Theory]
    [InlineData("/admin/", "http://localhost/admin/")]
    [InlineData("https://evil.example.com/admin/", "http://localhost/")]
    [InlineData("//evil.example.com/", "http://localhost/")]
    [InlineData("/", "http://localhost/")]
    [InlineData("/\\evil.example.com", "http://localhost/")]
    [InlineData("/admin/\r\nX: y", "http://localhost/")]
    public async Task Logout_ReturnTo_OnlyOwnRelativePath(string returnTo, string expected)
    {
        using HttpClient browser = StaffBrowser();

        HttpResponseMessage response = await LogoutAsync(browser, refresh: "refresh-1", idToken: "id-1", returnTo: returnTo);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, Assert.Single(_keycloak.BrowserLogouts).PostLogoutRedirect.ToString());
    }

    [Fact]
    public async Task Logout_WithIdToken_RefreshesFirst_SoTheHintIsNotExpired()
    {
        _keycloak.TokenResult = FakeIdentityProvider.Tokens("access-2", "refresh-2") with { IdToken = "id-fresh" };
        using HttpClient browser = StaffBrowser();

        HttpResponseMessage response = await LogoutAsync(browser, refresh: "refresh-1", idToken: "id-stale");

        Assert.Equal(["refresh-1"], _keycloak.Refreshes);
        Assert.Equal("id-fresh", Assert.Single(_keycloak.BrowserLogouts).IdToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Logout_WithIdToken_WhenRefreshFails_UsesTheCookieIdToken()
    {
        _keycloak.TokenResult = IdentityProviderErrors.GrantRejected();
        using HttpClient browser = StaffBrowser();

        await LogoutAsync(browser, refresh: "refresh-1", idToken: "id-1");

        Assert.Equal("id-1", Assert.Single(_keycloak.BrowserLogouts).IdToken);
    }

    [Fact]
    public async Task Logout_WithoutIdToken_IsTheUsualLogout()
    {
        using HttpClient browser = StaffBrowser();

        HttpResponseMessage response = await LogoutAsync(browser, refresh: "refresh-1", idToken: null);

        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("result").GetProperty("redirectTo").ValueKind);
        Assert.Equal(["refresh-1"], _keycloak.Logouts);
    }

    [Fact]
    public async Task Logout_InPlainProject_IgnoresIdTokenCookie()
    {
        using HttpClient browser = _factory.CreateBrowserClient();

        HttpResponseMessage response = await LogoutAsync(browser, refresh: "refresh-1", idToken: "id-1");

        Assert.Equal(["refresh-1"], _keycloak.Logouts);
        Assert.Empty(_keycloak.BrowserLogouts);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<HttpResponseMessage> CallbackAsync(HttpClient browser, string returnTo = "/admin/")
    {
        HttpResponseMessage login = await browser.GetAsync(new Uri($"/auth/login?return_to={Uri.EscapeDataString(returnTo)}", UriKind.Relative));
        string loginCookie = Assert.Single(Cookies(login), cookie => cookie.Name == LOGIN_COOKIE).Value.ToString();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"/auth/callback?code=c&state={_keycloak.LastAuthorization!.State}", UriKind.Relative));
        request.Headers.Add("Cookie", $"{LOGIN_COOKIE}={loginCookie}");
        return await browser.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> LogoutAsync(HttpClient browser, string refresh, string? idToken, string? returnTo = null)
    {
        string query = returnTo is null ? string.Empty : $"?return_to={Uri.EscapeDataString(returnTo)}";
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/auth/logout" + query, UriKind.Relative));
        request.Headers.Add("Cookie", $"{AuthCookies.REFRESH_TOKEN}={refresh}" + (idToken is null ? string.Empty : $"; {AuthCookies.ID_TOKEN}={idToken}"));
        request.Headers.Add(CsrfHeaderMiddleware.HEADER_NAME, "XMLHttpRequest");
        return await browser.SendAsync(request);
    }

    private static IList<SetCookieHeaderValue> Cookies(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? values) ? SetCookieHeaderValue.ParseList([.. values]) : [];
}
