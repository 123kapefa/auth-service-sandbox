using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Core.Authorization;
using AuthService.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// 19.6, ADR 0039: вход сотрудников заводит рабочий аккаунт приглашаемого коллеги по узкому ключу проекта (service.colleagues.invite). Аккаунт — без пароля и без прав,
/// на адрес из приглашения; уже есть — не создаётся второй. Только экземпляр Staff, только ключ с этим правом.
/// </summary>
public sealed class ColleagueAccountsTests : IClassFixture<AuthServiceWebFactory>
{
    private const string PATH = "/auth/services/colleague-accounts";
    private static readonly Guid _shopKey = Guid.NewGuid();

    private readonly AuthServiceWebFactory _factory;
    private readonly FakeIdentityAdmin _keycloak;

    public ColleagueAccountsTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        _keycloak = factory.IdentityAdmin;
        _keycloak.Reset();
    }

    private async Task<HttpResponseMessage> PostAsync(object body, string role = "Staff", params string[] permissions)
    {
        using HttpClient client = _factory.WithWebHostBuilder(builder => builder.UseSetting("Installation:Role", role)).CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            _factory.CreateServiceToken("service-shop", _shopKey, permissions.Length > 0 ? permissions : [AuthServicePermissions.ServiceAccess.COLLEAGUES_INVITE]));
        client.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        return await client.PostAsJsonAsync(new Uri(PATH, UriKind.Relative), body);
    }

    private static async Task<bool> CreatedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("result").GetProperty("created").GetBoolean();
    }

    [Fact]
    public async Task Email_CreatesAccount_WithoutPasswordAndWithUnverifiedEmail()
    {
        Assert.True(await CreatedAsync(await PostAsync(new { channel = "email", address = "  New.Colleague@Example.com " })));

        (Guid id, IReadOnlyDictionary<string, string> attributes) = Assert.Single(_keycloak.CreatedAttributes);
        Assert.Empty(attributes);
        Assert.False(_keycloak.Passwords.ContainsKey(id));
        AuthService.Core.Abstractions.IdentityUser user = (await _keycloak.GetUserAsync(id, default)).Value;
        Assert.Equal(("new.colleague@example.com", "new.colleague@example.com", false), (user.Username, user.Email, user.EmailVerified));
    }

    [Fact]
    public async Task Phone_CreatesAccount_WithPhoneAsLoginAndAttribute()
    {
        Assert.True(await CreatedAsync(await PostAsync(new { channel = "phone", address = "8 (999) 123-45-67" })));

        (Guid id, IReadOnlyDictionary<string, string> attributes) = Assert.Single(_keycloak.CreatedAttributes);
        Assert.Equal("+79991234567", attributes["phone"]);
        Assert.Equal("79991234567", (await _keycloak.GetUserAsync(id, default)).Value.Username);
    }

    [Fact]
    public async Task Repeat_ForSameAddress_DoesNotCreateSecondAccount()
    {
        Assert.True(await CreatedAsync(await PostAsync(new { channel = "email", address = "a@example.com" })));

        Assert.False(await CreatedAsync(await PostAsync(new { channel = "email", address = "A@example.com" })));
        Assert.Single(_keycloak.CreatedAttributes);
    }

    [Theory]
    [InlineData("sms", "a@example.com")]
    [InlineData("email", "not-an-address")]
    [InlineData("phone", "123")]
    [InlineData("email", "")]
    public async Task BadRequest_400(string channel, string address)
    {
        HttpResponseMessage response = await PostAsync(new { channel, address });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_keycloak.CreatedAttributes);
    }

    [Fact]
    public async Task KeyWithoutThePermission_Forbidden()
    {
        HttpResponseMessage response = await PostAsync(new { channel = "email", address = "a@example.com" }, "Staff", AuthServicePermissions.ServiceAccess.USERS_READ);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_keycloak.CreatedAttributes);
    }

    [Fact]
    public async Task InPlainProject_404()
    {
        HttpResponseMessage response = await PostAsync(new { channel = "email", address = "a@example.com" }, "Project");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(_keycloak.CreatedAttributes);
    }

    [Fact]
    public async Task WithoutKey_401()
    {
        using HttpClient client = _factory.WithWebHostBuilder(builder => builder.UseSetting("Installation:Role", "Staff")).CreateClient();
        client.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");

        HttpResponseMessage response = await client.PostAsJsonAsync(new Uri(PATH, UriKind.Relative), new { channel = "email", address = "a@example.com" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
