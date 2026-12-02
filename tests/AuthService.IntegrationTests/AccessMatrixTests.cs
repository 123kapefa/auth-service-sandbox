using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Contracts.Me;
using AuthService.IntegrationTests.Infrastructure;
using PlatformAuth;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>Матрица прав (бывшая check-api.sh): по каждому пользователю и режиму — куда пускают, а где 403 (без токена — 401).</summary>
public sealed class AccessMatrixTests(AuthServiceWebFactory factory) : IClassFixture<AuthServiceWebFactory>
{
    private const string UNKNOWN_USER = "00000000-0000-0000-0000-00000000dead";

    // Метод + путь. Боевые эндпоинты /me и админки, плюс тестовые маршруты для политик «роль + режим» и права profile.view
    // (боевых эндпоинтов, которые держались бы только на них, у сервиса нет).
    private static readonly (HttpMethod Method, string Path)[] _routes =
    [
        (HttpMethod.Get, "/me/"),
        (HttpMethod.Get, AccessProbeEndpoints.ADMIN_ONLY),
        (HttpMethod.Get, AccessProbeEndpoints.MANAGER_OR_ADMIN),
        (HttpMethod.Get, AccessProbeEndpoints.PROFILE),
        (HttpMethod.Get, "/auth/admin/users"),
        (HttpMethod.Put, $"/auth/admin/users/{UNKNOWN_USER}/restriction"),
        (HttpMethod.Put, $"/auth/admin/users/{UNKNOWN_USER}/role"),
        (HttpMethod.Get, "/auth/admin/audit"),
    ];

    private static readonly string[] _customerRoutes = ["/me/", AccessProbeEndpoints.PROFILE];

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public static TheoryData<TestUser, string[]> AllowedRoutes => new()
    {
        { TestUser.Customer, _customerRoutes },
        { TestUser.AdminInCustomerMode, _customerRoutes },
        { TestUser.ManagerInCustomerMode, _customerRoutes },
        { TestUser.AdminInAdminMode, [.. _routes.Select(route => route.Path)] },
        {
            TestUser.ManagerInManagerMode,
            [
                "/me/", AccessProbeEndpoints.MANAGER_OR_ADMIN, AccessProbeEndpoints.PROFILE, "/auth/admin/users",
                $"/auth/admin/users/{UNKNOWN_USER}/restriction",
            ]
        },
    };

    [Theory]
    [MemberData(nameof(AllowedRoutes))]
    public async Task User_GetsOkOnlyWhereAllowed_ElseForbidden(TestUser user, string[] allowed)
    {
        using HttpClient client = factory.CreateClientFor(user);

        foreach ((HttpMethod method, string path) in _routes)
        {
            using HttpResponseMessage response = await SendAsync(client, method, path);
            int code = (int)response.StatusCode;
            // Допущенный пользователь доходит до обработчика: ответ любой, кроме 401/403 (на чужой id — 404, на пустое тело — 400).
            bool ok = allowed.Contains(path) ? code is not (401 or 403) : code == 403;
            Assert.True(ok, $"{user}: {method} {path} → {code}, разрешено: {allowed.Contains(path)}");
        }
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (method == HttpMethod.Put)
        {
            request.Content = JsonContent.Create(new { });
            request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        }

        return client.SendAsync(request);
    }

    [Fact]
    public async Task Anonymous_GetsUnauthorizedEverywhere()
    {
        using HttpClient client = factory.CreateClientFor(null);

        foreach ((HttpMethod method, string path) in _routes)
        {
            using HttpResponseMessage response = await SendAsync(client, method, path);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{method} {path} → {(int)response.StatusCode}");
        }
    }

    [Fact]
    public async Task ForeignSignedToken_IsUnauthorized()
    {
        using var foreign = new AuthServiceWebFactory();
        using HttpClient client = factory.CreateClientFor(null);
        client.DefaultRequestHeaders.Authorization = new("Bearer", foreign.CreateToken(TestUser.AdminInAdminMode));

        HttpResponseMessage response = await client.GetAsync(new Uri(AccessProbeEndpoints.ADMIN_ONLY, UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AccessTokenCookie_AuthenticatesWithoutHeader()
    {
        using HttpClient client = factory.CreateClientFor(null);
        client.DefaultRequestHeaders.Add("Cookie", $"{AuthCookies.ACCESS_TOKEN}={factory.CreateToken(TestUser.AdminInAdminMode)}");

        HttpResponseMessage response = await client.GetAsync(new Uri(AccessProbeEndpoints.ADMIN_ONLY, UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Me_ReturnsTokenDataAndPermissionsOfActiveMode()
    {
        TestUser user = TestUser.ManagerInManagerMode;
        using HttpClient client = factory.CreateClientFor(user);

        JsonElement envelope = await client.GetFromJsonAsync<JsonElement>(new Uri("/me/", UriKind.Relative));

        MeResponse me = envelope.GetProperty("result").Deserialize<MeResponse>(_json)!;
        Assert.False(envelope.GetProperty("isError").GetBoolean());
        Assert.Equal(user.Id, me.Id);
        Assert.Equal(user.Phone, me.Phone);
        Assert.Equal(AuthModes.MANAGER, me.ActiveMode);
        Assert.Equal(["profile.view", "users.block", "users.view"], me.Permissions);
    }
}
