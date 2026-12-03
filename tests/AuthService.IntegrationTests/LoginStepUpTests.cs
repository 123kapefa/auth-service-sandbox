using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using AuthService.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.WebUtilities;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// GET /auth/login?reauth=true&amp;level=… — подтверждение действия (step-up, ADR 0031): вход заново; для second-factor — только если у человека
/// есть второй фактор, иначе 409 auth.second_factor_not_configured (сообщение вместо бесконечного круга «подтвердите — не подтвердилось»).
/// </summary>
[Collection(LoginCallbackCollection.NAME)]
public sealed class LoginStepUpTests
{
    private readonly AuthServiceWebFactory _factory;

    public LoginStepUpTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        factory.IdentityProvider.Reset();
        factory.IdentityAdmin.Reset();
        factory.IdentityAdmin.Add(TestUser.Customer, []);
    }

    [Theory]
    [InlineData("recent")]
    [InlineData("second-factor")]
    public async Task Level_AsksLoginPageToLoginAgain_EvenWithoutReauthParameter(string level)
    {
        using HttpClient browser = Browser(signedIn: false);

        HttpResponseMessage response = await browser.GetAsync(new Uri($"/auth/login?return_to=/&level={level}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("login", QueryHelpers.ParseQuery(response.Headers.Location!.Query)["prompt"]);
    }

    [Fact]
    public async Task SecondFactor_PersonWithoutFactor_Conflict_NotALoop()
    {
        using HttpClient browser = Browser(signedIn: true);

        HttpResponseMessage response = await browser.GetAsync(new Uri("/auth/login?return_to=/&reauth=true&level=second-factor", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("auth.second_factor_not_configured", await CodeAsync(response));
    }

    [Fact]
    public async Task SecondFactor_PersonWithFactor_GoesToLogin()
    {
        _factory.IdentityAdmin.EnableTwoFactor(TestUser.Customer);
        using HttpClient browser = Browser(signedIn: true);

        HttpResponseMessage response = await browser.GetAsync(new Uri("/auth/login?return_to=/&level=second-factor", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("login", QueryHelpers.ParseQuery(response.Headers.Location!.Query)["prompt"]);
    }

    [Fact]
    public async Task Recent_PersonWithoutFactor_StillGoesToLogin()
    {
        using HttpClient browser = Browser(signedIn: true);

        HttpResponseMessage response = await browser.GetAsync(new Uri("/auth/login?return_to=/&level=recent", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("paranoid")]
    public async Task UnknownLevel_BadRequest(string level)
    {
        using HttpClient browser = Browser(signedIn: false);

        HttpResponseMessage response = await browser.GetAsync(new Uri($"/auth/login?return_to=/&level={level}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("auth.step_up.unknown_level", await CodeAsync(response));
    }

    private HttpClient Browser(bool signedIn)
    {
        HttpClient browser = _factory.CreateBrowserClient();
        if (signedIn)
        {
            browser.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _factory.CreateToken(TestUser.Customer));
        }

        return browser;
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("error").GetProperty("messages")[0].GetProperty("code").GetString();
    }
}
