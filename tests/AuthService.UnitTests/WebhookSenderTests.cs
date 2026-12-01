using System.Net;
using System.Net.Sockets;
using System.Text;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Events;
using Microsoft.Extensions.Options;
using Xunit;

namespace AuthService.UnitTests;

/// <summary>
/// 14.2: отправка вебхука по сети — на локальном http-сервере: запрос и заголовки доходят, не 2xx и редирект — сбой, внутренние адреса закрыты политикой,
/// ответ читается ограниченно, медленный получатель обрывается по таймауту, в тексте ошибок нет адреса.
/// </summary>
public sealed class WebhookSenderTests : IDisposable
{
    private static readonly Dictionary<string, string> s_headers = new(StringComparer.Ordinal) { ["X-Auth-Event-Id"] = "evt-1", ["X-Auth-Signature"] = "v1=abc" };

    private readonly List<HttpListener> _listeners = [];

    [Fact]
    public async Task Post_ReachesReceiver_WithBodyAndHeaders()
    {
        Uri url = Serve(async context =>
        {
            Received.Add((context.Request.HttpMethod, context.Request.Headers["X-Auth-Event-Id"], context.Request.Headers["X-Auth-Signature"], await ReadAsync(context), context.Request.ContentType));
            context.Response.StatusCode = 200;
        });
        using WebhookSender sender = Create();

        await sender.SendAsync(url, "{\"id\":\"1\"}", s_headers, CancellationToken.None);

        (string method, string? id, string? signature, string body, string? contentType) = Assert.Single(Received);
        Assert.Equal("POST", method);
        Assert.Equal("evt-1", id);
        Assert.Equal("v1=abc", signature);
        Assert.Equal("{\"id\":\"1\"}", body);
        Assert.StartsWith("application/json", contentType, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(404)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task NotSuccess_IsFailure_WithStatusInMessage(int status)
    {
        Uri url = Serve(context =>
        {
            context.Response.StatusCode = status;
            return Task.CompletedTask;
        });
        using WebhookSender sender = Create();

        WebhookDeliveryException thrown = await Assert.ThrowsAsync<WebhookDeliveryException>(() => sender.SendAsync(url, "{}", s_headers, CancellationToken.None));

        Assert.Contains($"HTTP {status}", thrown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(url.Host, thrown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(url.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Redirect_IsNotFollowed_AndIsFailure()
    {
        int targetHits = 0;
        Uri target = Serve(context =>
        {
            Interlocked.Increment(ref targetHits);
            context.Response.StatusCode = 200;
            return Task.CompletedTask;
        });
        Uri url = Serve(context =>
        {
            context.Response.StatusCode = 302;
            context.Response.RedirectLocation = target.ToString();
            return Task.CompletedTask;
        });
        using WebhookSender sender = Create();

        WebhookDeliveryException thrown = await Assert.ThrowsAsync<WebhookDeliveryException>(() => sender.SendAsync(url, "{}", s_headers, CancellationToken.None));

        Assert.Contains("редирект", thrown.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, targetHits); // редирект на другой адрес не выполнен: иначе им обходили бы проверку адреса
    }

    [Fact]
    public async Task LoopbackReceiver_IsRefused_WhenInternalNetworksAreNotAllowed_AndNothingIsSent()
    {
        int hits = 0;
        Uri url = Serve(context =>
        {
            Interlocked.Increment(ref hits);
            context.Response.StatusCode = 200;
            return Task.CompletedTask;
        });
        using WebhookSender sender = Create(allowPrivate: false);

        WebhookDeliveryException thrown = await Assert.ThrowsAsync<WebhookDeliveryException>(() => sender.SendAsync(url, "{}", s_headers, CancellationToken.None));

        Assert.Contains("политик", thrown.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, hits);
    }

    [Fact]
    public async Task HostnameResolvingToLoopback_IsRefusedAtConnectTime()
    {
        // «localhost» проходит проверку по виду адреса (это не IP-литерал), но разрешается в loopback — соединение отклоняется политикой на этапе соединения.
        Uri local = Serve(context =>
        {
            context.Response.StatusCode = 200;
            return Task.CompletedTask;
        });
        var viaName = new Uri($"http://localhost:{local.Port}/hook");
        using WebhookSender sender = Create(allowPrivate: false, allowHttp: true);

        WebhookDeliveryException thrown = await Assert.ThrowsAsync<WebhookDeliveryException>(() => sender.SendAsync(viaName, "{}", s_headers, CancellationToken.None));

        Assert.Contains("внутрен", thrown.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PlainHttp_IsRefused_ByDefault()
    {
        Uri url = Serve(context =>
        {
            context.Response.StatusCode = 200;
            return Task.CompletedTask;
        });
        using WebhookSender sender = Create(allowHttp: false, allowPrivate: true);

        await Assert.ThrowsAsync<WebhookDeliveryException>(() => sender.SendAsync(url, "{}", s_headers, CancellationToken.None));
    }

    [Fact]
    public async Task HugeResponse_IsReadOnlyUpToTheLimit_AndStillSuccess()
    {
        Uri url = Serve(async context =>
        {
            context.Response.StatusCode = 200;
            context.Response.ContentLength64 = 50_000_000;
            byte[] chunk = new byte[64 * 1024];
            try
            {
                for (int sent = 0; sent < 50_000_000; sent += chunk.Length)
                {
                    await context.Response.OutputStream.WriteAsync(chunk);
                }
            }
            catch (Exception exception) when (exception is HttpListenerException or IOException)
            {
                // Клиент закрыл соединение, прочитав сколько хотел, — так и задумано.
            }
        });
        using WebhookSender sender = Create(maxResponseBytes: 1024);

        await sender.SendAsync(url, "{}", s_headers, CancellationToken.None);
    }

    [Fact]
    public async Task SlowReceiver_IsCutOffByTimeout_AsFailureNotAsCancellation()
    {
        Uri url = Serve(async context =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            context.Response.StatusCode = 200;
        });
        using WebhookSender sender = Create(timeoutSeconds: 1);

        WebhookDeliveryException thrown = await Assert.ThrowsAsync<WebhookDeliveryException>(() => sender.SendAsync(url, "{}", s_headers, CancellationToken.None));

        Assert.Contains("не ответил", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Shutdown_IsCancellation_NotDeliveryFailure()
    {
        Uri url = Serve(async context =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            context.Response.StatusCode = 200;
        });
        using WebhookSender sender = Create(timeoutSeconds: 30);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sender.SendAsync(url, "{}", s_headers, cts.Token));
    }

    [Fact]
    public async Task NobodyListens_IsFailure_WithoutAddress()
    {
        int port = FreePort();
        var url = new Uri($"http://127.0.0.1:{port}/hook");
        using WebhookSender sender = Create();

        WebhookDeliveryException thrown = await Assert.ThrowsAsync<WebhookDeliveryException>(() => sender.SendAsync(url, "{}", s_headers, CancellationToken.None));

        Assert.DoesNotContain("127.0.0.1", thrown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(port.ToString(System.Globalization.CultureInfo.InvariantCulture), thrown.Message, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        foreach (HttpListener listener in _listeners)
        {
            listener.Close();
        }
    }

    private List<(string Method, string? Id, string? Signature, string Body, string? ContentType)> Received { get; } = [];

    private static WebhookSender Create(bool allowPrivate = true, bool allowHttp = true, int timeoutSeconds = 5, int maxResponseBytes = 65536) =>
        new(Options.Create(new EventsOptions { AllowHttp = allowHttp, AllowPrivateAddresses = allowPrivate, TimeoutSeconds = timeoutSeconds, MaxResponseBytes = maxResponseBytes }));

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static async Task<string> ReadAsync(HttpListenerContext context)
    {
        using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    private Uri Serve(Func<HttpListenerContext, Task> handle)
    {
        int port = FreePort();
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _listeners.Add(listener);
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await handle(context);
                        context.Response.Close();
                    }
                    catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException or IOException)
                    {
                        // Клиент ушёл раньше ответа.
                    }
                });
            }
        });
        return new Uri($"http://127.0.0.1:{port}/hook");
    }
}
