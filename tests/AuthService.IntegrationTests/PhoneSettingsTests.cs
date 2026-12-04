using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Core.Abstractions;
using AuthService.Domain.AuditLog;
using AuthService.IntegrationTests.Infrastructure;
using PlatformAuth;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>Поле номера проекта: страна по умолчанию (только админ проекта), страны проекта — из стран кодов, журнал действий.</summary>
public sealed class PhoneSettingsTests : IClassFixture<AuthServiceWebFactory>
{
    private const string SETTINGS = "/auth/admin/phone-settings";

    private readonly AuthServiceWebFactory _factory;

    public PhoneSettingsTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        factory.Phone.Reset();
        factory.AuditLog.Reset();
        factory.IdentityAdmin.Reset();
        factory.IdentityAdmin.Add(TestUser.Customer, []);
        factory.IdentityAdmin.Add(TestUser.AdminInAdminMode, [AuthModes.ADMIN]);
    }

    [Fact]
    public async Task Get_DefaultCountry_ProjectCountriesAndCatalog()
    {
        JsonElement settings = await ResultAsync(await SendAsync(HttpMethod.Get, SETTINGS));

        Assert.Equal("RU", settings.GetProperty("defaultCountry").GetString());
        Assert.Equal(["RU", "KZ"], settings.GetProperty("countries").EnumerateArray().Select(country => country.GetProperty("code").GetString()));
        Assert.Equal(3, settings.GetProperty("catalog").GetArrayLength());
        JsonElement first = settings.GetProperty("countries")[0];
        Assert.Equal(("Россия", "7"), (first.GetProperty("name").GetString(), first.GetProperty("dial").GetString()));
    }

    [Fact]
    public async Task Set_Saved_Audited_OldAndNew()
    {
        JsonElement settings = await ResultAsync(await SendAsync(HttpMethod.Put, SETTINGS, new { defaultCountry = "KZ" }));

        Assert.Equal("KZ", settings.GetProperty("defaultCountry").GetString());
        Assert.Equal("KZ", _factory.Phone.DefaultCountry);
        AuditEntry entry = Assert.Single(_factory.AuditLog.Entries);
        Assert.Equal((AuditActions.PROJECT_PHONE_CHANGED, AuditActions.PROJECT_OBJECT), (entry.Action, entry.ObjectType));
        using JsonDocument changes = JsonDocument.Parse(entry.Changes);
        JsonElement country = changes.RootElement.GetProperty("defaultCountry");
        Assert.Equal(("RU", "KZ"), (country.GetProperty("old").GetString(), country.GetProperty("new").GetString()));
    }

    [Fact]
    public async Task Set_Unchanged_NotSaved_NotAudited()
    {
        await ResultAsync(await SendAsync(HttpMethod.Put, SETTINGS, new { defaultCountry = "RU" }));

        Assert.Equal(0, _factory.Phone.Saves);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Theory]
    [InlineData("""{ }""", "value.is.required")]
    [InlineData("""{ "defaultCountry": "" }""", "value.is.required")]
    [InlineData("""{ "defaultCountry": "XX" }""", "value.is.invalid")]
    [InlineData("""{ "defaultCountry": "ru" }""", "value.is.invalid")]
    public async Task Set_UnknownCountry_BadRequest_NothingSaved(string body, string code)
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.AdminInAdminMode);
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        HttpResponseMessage response = await client.PutAsync(new Uri(SETTINGS, UriKind.Relative), content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument error = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement message = error.RootElement.GetProperty("error").GetProperty("messages")[0];
        Assert.Equal(code, message.GetProperty("code").GetString());
        Assert.Equal("defaultCountry", message.GetProperty("invalidField").GetString());
        Assert.Equal(0, _factory.Phone.Saves);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task Set_KeycloakRefused_Error_NotAudited()
    {
        _factory.Phone.Failure = ProjectPhoneErrors.NotInstalled();

        HttpResponseMessage response = await SendAsync(HttpMethod.Put, SETTINGS, new { defaultCountry = "KZ" });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("phone.not_installed", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    public static TheoryData<string> NotProjectAdmins => new() { "manager", "admin-in-customer-mode", "customer" };

    [Theory]
    [MemberData(nameof(NotProjectAdmins))]
    public async Task NotProjectAdmin_Forbidden(string who)
    {
        TestUser caller = who switch
        {
            "manager" => TestUser.ManagerInManagerMode,
            "admin-in-customer-mode" => TestUser.AdminInCustomerMode,
            _ => TestUser.Customer,
        };

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, SETTINGS, caller: caller)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Put, SETTINGS, new { defaultCountry = "KZ" }, caller)).StatusCode);
        Assert.Equal(0, _factory.Phone.Saves);
    }

    [Fact]
    public async Task Anonymous_Unauthorized()
    {
        using HttpClient client = _factory.CreateClientFor(null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri(SETTINGS, UriKind.Relative))).StatusCode);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, TestUser? caller = null)
    {
        using HttpClient client = _factory.CreateClientFor(caller ?? TestUser.AdminInAdminMode);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ResultAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("result").Clone();
    }
}
