using System.Net;
using System.Text;
using System.Text.Json;
using AuthService.Core.Features.Installation;
using AuthService.Infrastructure.Keycloak;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AuthService.UnitTests;

/// <summary>19.6: проект просит вход сотрудников завести аккаунт коллеги ключом проекта: токен берётся один раз и кэшируется, любой сбой — «недоступен», секрет никуда не уходит, кроме токен-эндпоинта.</summary>
public sealed class HttpStaffDirectoryTests
{
    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(string Url, string Body, string? Authorization)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri!.ToString(), body, request.Headers.Authorization?.ToString()));
            return answer(request);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private static readonly StaffDirectoryOptions s_options = new()
    {
        ServiceUrl = "http://auth-service-staff:8080",
        TokenUrl = "http://auth-keycloak:8180/realms/staff/protocol/openid-connect/token",
        ClientId = "shop-colleagues",
        ClientSecret = "top-secret-value",
    };

    private static (HttpStaffDirectory Directory, Stub Stub) Create(Func<HttpRequestMessage, HttpResponseMessage> answer, StaffDirectoryOptions? options = null)
    {
        var stub = new Stub(answer);
        var directory = new HttpStaffDirectory(new HttpClient(stub), Options.Create(options ?? s_options), new StaffTokenCache(), TimeProvider.System, NullLogger<HttpStaffDirectory>.Instance);
        return (directory, stub);
    }

    private static HttpResponseMessage Normal(HttpRequestMessage request) =>
        request.RequestUri!.AbsolutePath.EndsWith("/token", StringComparison.Ordinal)
            ? Json(HttpStatusCode.OK, new { access_token = "jwt-1", expires_in = 300 })
            : Json(HttpStatusCode.OK, new { result = new { created = true } });

    [Fact]
    public async Task AsksForAToken_ThenCreatesTheAccount_WithBearerAndNormalizedBody()
    {
        (HttpStaffDirectory directory, Stub stub) = Create(Normal);

        var result = await directory.EnsureColleagueAccountAsync("email", "a@example.com", default);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, stub.Requests.Count);
        Assert.Contains("grant_type=client_credentials", stub.Requests[0].Body, StringComparison.Ordinal);
        Assert.Equal("http://auth-service-staff:8080/auth/services/colleague-accounts", stub.Requests[1].Url);
        Assert.Equal("Bearer jwt-1", stub.Requests[1].Authorization);
        Assert.Contains("\"address\":\"a@example.com\"", stub.Requests[1].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TokenIsCached_BetweenCalls()
    {
        (HttpStaffDirectory directory, Stub stub) = Create(Normal);

        await directory.EnsureColleagueAccountAsync("email", "a@example.com", default);
        await directory.EnsureColleagueAccountAsync("email", "b@example.com", default);

        Assert.Equal(1, stub.Requests.Count(request => request.Url.EndsWith("/token", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task SecretGoesOnlyToTheTokenEndpoint()
    {
        (HttpStaffDirectory directory, Stub stub) = Create(Normal);

        await directory.EnsureColleagueAccountAsync("email", "a@example.com", default);

        Assert.Contains("top-secret-value", stub.Requests[0].Body, StringComparison.Ordinal);
        Assert.DoesNotContain("top-secret-value", stub.Requests[1].Body + stub.Requests[1].Url + stub.Requests[1].Authorization, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task StaffRefuses_IsUnavailable(HttpStatusCode status)
    {
        (HttpStaffDirectory directory, _) = Create(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/token", StringComparison.Ordinal) ? Json(HttpStatusCode.OK, new { access_token = "jwt", expires_in = 300 }) : Json(status, new { }));

        var result = await directory.EnsureColleagueAccountAsync("email", "a@example.com", default);

        Assert.Equal("invitation.staff_unavailable", result.Error.Messages[0].Code);
    }

    [Fact]
    public async Task TokenEndpointRefuses_IsUnavailable_AndNoAccountRequestIsSent()
    {
        (HttpStaffDirectory directory, Stub stub) = Create(_ => Json(HttpStatusCode.Unauthorized, new { error = "unauthorized_client" }));

        var result = await directory.EnsureColleagueAccountAsync("email", "a@example.com", default);

        Assert.True(result.IsFailure);
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task NotConfigured_IsUnavailable_WithoutAnyRequest()
    {
        (HttpStaffDirectory directory, Stub stub) = Create(Normal, new StaffDirectoryOptions());

        var result = await directory.EnsureColleagueAccountAsync("email", "a@example.com", default);

        Assert.True(result.IsFailure);
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task NetworkFailure_IsUnavailable()
    {
        (HttpStaffDirectory directory, _) = Create(_ => throw new HttpRequestException("down"));

        var result = await directory.EnsureColleagueAccountAsync("email", "a@example.com", default);

        Assert.True(result.IsFailure);
    }
}
