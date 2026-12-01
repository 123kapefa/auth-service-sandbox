using System.Net;
using System.Net.Sockets;
using System.Text;
using AuthService.Core.Abstractions;
using Microsoft.Extensions.Options;

namespace AuthService.Core.Features.Events;

/// <summary>
/// Отправка вебхука (14.2) с защитой от обращения внутрь сети и от медленного или болтливого получателя: IP проверяется в момент соединения
/// (<see cref="WebhookAddressPolicy"/>) и по нему же идёт соединение (имя второй раз не разрешается); переходы по редиректам не выполняются (редирект мог бы увести
/// на внутренний адрес в обход проверки); прокси и cookie не используются; ответ читается не больше <see cref="EventsOptions.MaxResponseBytes"/>, ждём не дольше
/// <see cref="EventsOptions.TimeoutSeconds"/>. В тексте ошибок нет ни адреса, ни заголовков, ни ответа получателя: он попадает в журнал, админку и очередь.
/// </summary>
public sealed class WebhookSender : IWebhookSender, IDisposable
{
    private readonly EventsOptions _options;
    private readonly HttpClient _client;

    public WebhookSender(IOptions<EventsOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;

        SocketsHttpHandler handler = new()
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 1, 60)),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2), // имя перечитывается: сменившийся адрес получателя подхватывается
            ConnectCallback = ConnectAsync,
        };
        _client = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 1, 60)) };
    }

    public async Task SendAsync(Uri url, string body, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(headers);

        if (!WebhookAddressPolicy.IsUrlAllowed(url, _options.AllowHttp, _options.AllowPrivateAddresses, out string? reason))
        {
            throw new WebhookDeliveryException("Адрес запрещён политикой: " + reason);
        }

        using HttpRequestMessage request = new(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        foreach (KeyValuePair<string, string> header in headers)
        {
            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        // Срок — на всю доставку, включая чтение ответа: получатель, отдающий тело по байту в секунду, не должен держать очередь.
        using CancellationTokenSource total = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        total.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 1, 60)));
        try
        {
            using HttpResponseMessage response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, total.Token);
            int status = (int)response.StatusCode;
            if (status is >= 300 and < 400)
            {
                throw new WebhookDeliveryException($"Получатель ответил редиректом (HTTP {status}); редиректы не выполняются.");
            }

            if (status is < 200 or >= 300)
            {
                throw new WebhookDeliveryException($"Получатель ответил HTTP {status}.");
            }

            await DrainAsync(response, total.Token);
        }
        catch (HttpRequestException exception)
        {
            // Внутри — исключение политики или ошибка сети; текст самого исключения содержит имя хоста, поэтому наружу идёт только его вид.
            throw exception.InnerException is WebhookDeliveryException policy
                ? new WebhookDeliveryException(policy.Message)
                : new WebhookDeliveryException($"Нет соединения с получателем ({exception.HttpRequestError}).");
        }
        catch (IOException)
        {
            throw new WebhookDeliveryException("Соединение с получателем оборвано при чтении ответа.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new WebhookDeliveryException($"Получатель не ответил за {_options.TimeoutSeconds} с.");
        }
    }

    public void Dispose() => _client.Dispose();

    // Тело ответа нам не нужно: читаем не больше предела, чтобы соединение закрылось штатно, и бросаем остальное.
    private async Task DrainAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        byte[] buffer = new byte[4096];
        long left = Math.Max(0, _options.MaxResponseBytes);
        while (left > 0)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancellationToken);
            if (read == 0)
            {
                return;
            }

            left -= read;
        }
    }

    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        DnsEndPoint endpoint = context.DnsEndPoint;
        IPAddress[] resolved = IPAddress.TryParse(endpoint.Host, out IPAddress? literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(endpoint.Host, cancellationToken);
        IPAddress[] allowed = [.. resolved.Where(address => WebhookAddressPolicy.IsAddressAllowed(address, _options.AllowPrivateAddresses))];
        if (allowed.Length == 0)
        {
            throw new WebhookDeliveryException("Адрес получателя указывает во внутреннюю сеть или не разрешается.");
        }

        // Соединяемся именно с проверенным IP: повторное разрешение имени дало бы шанс подменить ответ DNS между проверкой и соединением.
        SocketException? last = null;
        foreach (IPAddress address in allowed)
        {
            Socket socket = new(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, endpoint.Port), cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException exception)
            {
                socket.Dispose();
                last = exception;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw new HttpRequestException(HttpRequestError.ConnectionError, "Соединение не установлено.", last);
    }
}
