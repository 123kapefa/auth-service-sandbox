using System.Net;
using System.Text;
using AuthService.Events;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Shared.UnitTests;

// Приём событий: подпись, свежесть, повтор, неизвестный тип, сбой обработчика; формат ошибки — общий (14.4).
public sealed class AuthServiceEventsTests
{
    private const string SECRET = "whsec_test-secret";
    private const string USER = "0b0f6a4e-6a3c-4a0e-9a53-7a3f6c1a9d11";

    [Fact]
    public void Signature_Roundtrip_And_Tampering()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        long ts = now.ToUnixTimeSeconds();
        string signature = WebhookSignature.Sign(SECRET, ts, "{}");
        TimeSpan tolerance = TimeSpan.FromMinutes(5);

        Assert.Equal(SignatureResult.Valid, WebhookSignature.Verify([SECRET], Str(ts), signature, "{}", now, tolerance));
        Assert.Equal(SignatureResult.Invalid, WebhookSignature.Verify([SECRET], Str(ts), signature, "{ }", now, tolerance));
        Assert.Equal(SignatureResult.Invalid, WebhookSignature.Verify(["other"], Str(ts), signature, "{}", now, tolerance));
        Assert.Equal(SignatureResult.Invalid, WebhookSignature.Verify([SECRET], Str(ts + 1), signature, "{}", now, tolerance));
        Assert.Equal(SignatureResult.Missing, WebhookSignature.Verify([SECRET], Str(ts), null, "{}", now, tolerance));
        Assert.Equal(SignatureResult.Expired, WebhookSignature.Verify([SECRET], Str(ts), signature, "{}", now.AddMinutes(6), tolerance));
    }

    [Fact]
    public async Task ValidEvent_CallsHandler_AndRepeatIsSkipped()
    {
        List<AuthServiceEvent> received = [];
        await using Receiver receiver = await Receiver.StartAsync(events => events.On(AuthEventTypes.USER_BLOCKED, (e, _) =>
        {
            received.Add(e);
            return Task.CompletedTask;
        }));
        string body = Body("evt-1", AuthEventTypes.USER_BLOCKED);

        Assert.Equal(HttpStatusCode.NoContent, (await receiver.PostAsync(body, SECRET)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await receiver.PostAsync(body, SECRET)).StatusCode); // повтор той же доставки

        AuthServiceEvent single = Assert.Single(received);
        Assert.Equal("evt-1", single.Id);
        Assert.Equal(Guid.Parse(USER), single.UserId);
        Assert.Equal("spam", single.Data.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task WrongSignature_Returns401_InCommonErrorFormat_AndHandlerNotCalled()
    {
        int calls = 0;
        await using Receiver receiver = await Receiver.StartAsync(events => events.On(AuthEventTypes.USER_BLOCKED, (_, _) =>
        {
            calls++;
            return Task.CompletedTask;
        }));

        using HttpResponseMessage response = await receiver.PostAsync(Body("evt-2", AuthEventTypes.USER_BLOCKED), "whsec_wrong");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        string json = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"code\":\"events.signature_invalid\"", json, StringComparison.Ordinal);
        Assert.Contains("\"isError\":true", json, StringComparison.Ordinal);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task StaleTimestamp_IsRejected()
    {
        await using Receiver receiver = await Receiver.StartAsync(events => events.On(AuthEventTypes.USER_BLOCKED, (_, _) => Task.CompletedTask));

        using HttpResponseMessage response = await receiver.PostAsync(
            Body("evt-3", AuthEventTypes.USER_BLOCKED), SECRET, DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("events.timestamp_expired", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnsignedRequest_Returns401()
    {
        await using Receiver receiver = await Receiver.StartAsync(_ => { });

        using HttpResponseMessage response = await receiver.Client.PostAsync(
            receiver.Url, new StringContent(Body("evt-4", AuthEventTypes.USER_BLOCKED), Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("events.signature_missing", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnknownType_IsAcknowledged_WithoutHandlers()
    {
        int calls = 0;
        await using Receiver receiver = await Receiver.StartAsync(events => events.On(AuthEventTypes.USER_BLOCKED, (_, _) =>
        {
            calls++;
            return Task.CompletedTask;
        }));

        using HttpResponseMessage response = await receiver.PostAsync(Body("evt-5", "user.something_new"), SECRET);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task HandlerFailure_Returns500_AndRedeliveryIsProcessed()
    {
        int calls = 0;
        await using Receiver receiver = await Receiver.StartAsync(events => events.On(AuthEventTypes.USER_BLOCKED, (_, _) =>
        {
            calls++;
            return calls == 1 ? throw new InvalidOperationException("boom") : Task.CompletedTask;
        }));
        string body = Body("evt-6", AuthEventTypes.USER_BLOCKED);

        using HttpResponseMessage first = await receiver.PostAsync(body, SECRET);
        using HttpResponseMessage second = await receiver.PostAsync(body, SECRET);

        Assert.Equal(HttpStatusCode.InternalServerError, first.StatusCode);
        string json = await first.Content.ReadAsStringAsync();
        Assert.Contains("events.handler_failed", json, StringComparison.Ordinal);
        Assert.DoesNotContain("boom", json, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task BrokenBody_Returns400_AndOversizeReturns413()
    {
        await using Receiver receiver = await Receiver.StartAsync(events => events.On(AuthEventTypes.USER_BLOCKED, (_, _) => Task.CompletedTask));

        using HttpResponseMessage broken = await receiver.PostAsync("{\"id\":\"x\"}", SECRET);
        using HttpResponseMessage big = await receiver.PostAsync(new string(' ', 70_000), SECRET);

        Assert.Equal(HttpStatusCode.BadRequest, broken.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
    }

    [Fact]
    public async Task PreviousSecret_IsAccepted_DuringRotation()
    {
        int calls = 0;
        await using Receiver receiver = await Receiver.StartAsync(
            events => events.On(AuthEventTypes.USER_BLOCKED, (_, _) =>
            {
                calls++;
                return Task.CompletedTask;
            }),
            previousSecret: "whsec_old");

        using HttpResponseMessage response = await receiver.PostAsync(Body("evt-7", AuthEventTypes.USER_BLOCKED), "whsec_old");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(1, calls);
    }

    private static string Str(long value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Body(string id, string type) =>
        "{\"id\":\"" + id + "\",\"type\":\"" + type + "\",\"occurredAt\":\"2026-12-01T10:00:00+00:00\",\"userId\":\"" + USER
        + "\",\"app\":null,\"data\":{\"reason\":\"spam\"}}";

    private sealed class Receiver : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private Receiver(WebApplication app, string url)
        {
            _app = app;
            Url = url;
            Client = new HttpClient();
        }

        public string Url { get; }

        public HttpClient Client { get; }

        public static async Task<Receiver> StartAsync(Action<AuthServiceEventsBuilder> configure, string? previousSecret = null)
        {
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AuthServiceEvents:SigningSecret"] = SECRET,
                ["AuthServiceEvents:PreviousSigningSecret"] = previousSecret,
            });
            builder.Services.AddAuthServiceEvents(builder.Configuration, configure);
            WebApplication app = builder.Build();
            app.MapAuthServiceEvents();
            await app.StartAsync();
            return new Receiver(app, app.Urls.First() + "/auth/events");
        }

        public Task<HttpResponseMessage> PostAsync(string body, string secret, long? timestamp = null)
        {
            long ts = timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            HttpRequestMessage request = new(HttpMethod.Post, Url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            request.Headers.Add("X-Auth-Timestamp", Str(ts));
            request.Headers.Add("X-Auth-Signature", WebhookSignature.Sign(secret, ts, body));
            return Client.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.DisposeAsync();
        }
    }
}
