using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Contracts.Me;
using AuthService.IntegrationTests.Infrastructure;
using PlatformAuth;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// Матрица прав (бывшая check-api.sh): по каждому пользователю и режиму — где запрос доходит до обработчика (код ответа из явного списка), а где 403 с кодом
/// причины (auth.permission_missing или auth.mode_required); без токена — 401. Живую проверку на настоящих токенах делает scripts/keycloak/check-admin.sh.
/// </summary>
public sealed class AccessMatrixTests(AuthServiceWebFactory factory) : IClassFixture<AuthServiceWebFactory>
{
    private const string UNKNOWN_USER = "00000000-0000-0000-0000-00000000dead";

    private const string MODE = "auth.mode_required";
    private const string PERMISSION = "auth.permission_missing";

    // Боевые эндпоинты /me и админки, плюс тестовые маршруты для политик «роль + режим» и права profile.view (боевых эндпоинтов, которые держались бы только на них,
    // у сервиса нет). У каждого: какие коды ответа допустимы, когда запрос дошёл до обработчика (а не «любой, кроме 401/403»), и какой код ошибки у отказа 403.
    // PUT с пустым телом на несуществующий id: обработчик отвечает 400 (нет поля), 404 (нет пользователя) или 409 — явный список, а не «что угодно».
    private static readonly int[] _reachedHandler = [(int)HttpStatusCode.OK];
    private static readonly int[] _reachedHandlerWithEmptyBody = [(int)HttpStatusCode.BadRequest, (int)HttpStatusCode.NotFound, (int)HttpStatusCode.Conflict];

    private static readonly Route[] _routes =
    [
        new(HttpMethod.Get, "/me/", _reachedHandler, PERMISSION),
        new(HttpMethod.Get, AccessProbeEndpoints.ADMIN_ONLY, _reachedHandler, MODE),
        new(HttpMethod.Get, AccessProbeEndpoints.MANAGER_OR_ADMIN, _reachedHandler, MODE),
        new(HttpMethod.Get, AccessProbeEndpoints.PROFILE, _reachedHandler, PERMISSION),
        new(HttpMethod.Get, "/auth/admin/users", _reachedHandler, PERMISSION),
        new(HttpMethod.Put, $"/auth/admin/users/{UNKNOWN_USER}/restriction", _reachedHandlerWithEmptyBody, PERMISSION),
        new(HttpMethod.Put, $"/auth/admin/users/{UNKNOWN_USER}/role", _reachedHandlerWithEmptyBody, PERMISSION),
        new(HttpMethod.Get, "/auth/admin/audit", _reachedHandler, PERMISSION),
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
    public async Task User_ReachesHandlerOnlyWhereAllowed_ElseForbiddenWithCode(TestUser user, string[] allowed)
    {
        factory.IdentityAdmin.Reset(); // каталог ролей приложения нужен списку пользователей (без него — apps.not_found), как в остальных тестах админки
        using HttpClient client = factory.CreateClientFor(user);

        foreach (Route route in _routes)
        {
            using HttpResponseMessage response = await SendAsync(client, route.Method, route.Path);
            int code = (int)response.StatusCode;
            if (allowed.Contains(route.Path))
            {
                Assert.True(route.Reached.Contains(code), $"{user}: {route.Method} {route.Path} → {code} {await response.Content.ReadAsStringAsync()}, ожидали обработчик: {string.Join("/", route.Reached)}");
            }
            else
            {
                Assert.True(code == 403, $"{user}: {route.Method} {route.Path} → {code}, ожидали 403");
                Assert.Equal(route.ForbiddenCode, await ErrorCodeAsync(response));
            }
        }
    }

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("error").GetProperty("messages")[0].GetProperty("code").GetString();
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

    private sealed record Route(HttpMethod Method, string Path, int[] Reached, string ForbiddenCode);

    [Fact]
    public async Task Anonymous_GetsUnauthorizedEverywhere()
    {
        using HttpClient client = factory.CreateClientFor(null);

        foreach (Route route in _routes)
        {
            using HttpResponseMessage response = await SendAsync(client, route.Method, route.Path);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{route.Method} {route.Path} → {(int)response.StatusCode}");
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
