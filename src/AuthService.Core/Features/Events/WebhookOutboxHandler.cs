using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AuthService.Core.Abstractions;
using AuthService.Domain.Events;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AuthService.Core.Features.Events;

/// <summary>
/// Доставка событий подписчикам вебхуком (14.2): получатель очереди (<see cref="IOutboxHandler"/>). Сообщение несёт id подписки; тело запроса —
/// событие с id сообщения очереди (он один на все повторы: получатель отбрасывает уже обработанное), заголовки — подпись.
/// <list type="bullet">
/// <item><c>X-Auth-Event-Id</c> — id события; <c>X-Auth-Event-Type</c> — тип; <c>X-Auth-Delivery-Attempt</c> — номер попытки.</item>
/// <item><c>X-Auth-Timestamp</c> — время отправки (секунды Unix), <c>X-Auth-Key-Version</c> — версия ключа подписки.</item>
/// <item><c>X-Auth-Signature: v1=&lt;hex&gt;</c> — HMAC-SHA256 от «{timestamp}.{тело}» ключом подписки. Получатель проверяет подпись и свежесть времени (повтор записанного запроса отсекается).</item>
/// </list>
/// Подписку выключили или удалили, пока сообщение ждало, — оно пропускается (не ошибка). Не вышло — исключение: очередь повторит позже; итог попытки
/// записывается в подписку, чтобы админ видел, что не доходит.
/// </summary>
public sealed partial class WebhookOutboxHandler(
    IServiceScopeFactory scopes,
    IWebhookSender sender,
    IDataProtectionProvider dataProtection,
    TimeProvider timeProvider,
    ILogger<WebhookOutboxHandler> logger) : IOutboxHandler
{
    /// <summary>Назначение защиты ключа подписки: им шифруется ключ в базе (как токены управления ключами сервисов).</summary>
    public const string SECRET_PURPOSE = "AuthService.Events.SubscriptionSecret";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    private readonly IDataProtector _protector = dataProtection.CreateProtector(SECRET_PURPOSE);

    public async Task DeliverAsync(OutboxDelivery message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (JsonNode.Parse(message.PayloadJson) is not JsonObject payload
            || payload["subscriptionId"]?.GetValue<Guid>() is not { } subscriptionId)
        {
            return; // не событие подписчикам: очередь общая, другой получатель разберётся
        }

        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        IEventSubscriptionStore store = scope.ServiceProvider.GetRequiredService<IEventSubscriptionStore>();
        EventSubscription? subscription = await store.FindAsync(subscriptionId, cancellationToken);
        if (subscription is not { Enabled: true })
        {
            AuthMetrics.WebhookResult("skipped");
            return;
        }

        string body = Body(message, payload);
        DateTimeOffset now = timeProvider.GetUtcNow();
        try
        {
            if (!Uri.TryCreate(subscription.Url, UriKind.Absolute, out Uri? url))
            {
                throw new WebhookDeliveryException("Адрес подписки не разобрать.");
            }

            await sender.SendAsync(url, body, Headers(message, subscription, body, now), cancellationToken);
        }
        catch (WebhookDeliveryException exception)
        {
            AuthMetrics.WebhookResult("failed");
            await RecordQuietlyAsync(store, subscription.Id, exception.Message, cancellationToken);
            throw;
        }

        AuthMetrics.WebhookResult("delivered");
        await RecordQuietlyAsync(store, subscription.Id, null, cancellationToken);
    }

    /// <summary>Ключ подписки в открытом виде (для показа при выдаче и для подписи).</summary>
    public static string NewSecret() => "whsec_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Подпись тела: HMAC-SHA256 от «{timestamp}.{тело}», строка вида <c>v1=…</c>.</summary>
    public static string Sign(string secret, long timestamp, string body)
    {
        byte[] hash = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes(timestamp.ToString(CultureInfo.InvariantCulture) + "." + body));
        return "v1=" + Convert.ToHexStringLower(hash);
    }

    // Тело — то, что получатель видит: id события первым, затем тип, время, пользователь, приложение и данные. Подписка — внутренняя деталь и наружу не идёт.
    private static string Body(OutboxDelivery message, JsonObject payload)
    {
        JsonObject body = new()
        {
            ["id"] = message.Id.ToString(),
            ["type"] = payload["type"]?.DeepClone(),
            ["occurredAt"] = payload["occurredAt"]?.DeepClone(),
            ["userId"] = payload["userId"]?.DeepClone(),
            ["app"] = payload["app"]?.DeepClone(),
            ["data"] = payload["data"]?.DeepClone(),
        };
        return body.ToJsonString(_json);
    }

    private Dictionary<string, string> Headers(OutboxDelivery message, EventSubscription subscription, string body, DateTimeOffset now)
    {
        long timestamp = now.ToUnixTimeSeconds();
        string secret = _protector.Unprotect(subscription.ProtectedSecret);
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["User-Agent"] = "auth-service-webhooks/1",
            ["X-Auth-Event-Id"] = message.Id.ToString(),
            ["X-Auth-Event-Type"] = message.Type,
            ["X-Auth-Delivery-Attempt"] = message.Attempt.ToString(CultureInfo.InvariantCulture),
            ["X-Auth-Timestamp"] = timestamp.ToString(CultureInfo.InvariantCulture),
            ["X-Auth-Key-Version"] = subscription.SecretVersion.ToString(CultureInfo.InvariantCulture),
            ["X-Auth-Signature"] = Sign(secret, timestamp, body),
        };
    }

    private async Task RecordQuietlyAsync(IEventSubscriptionStore store, Guid id, string? error, CancellationToken cancellationToken)
    {
        try
        {
            await store.RecordDeliveryAsync(id, error, timeProvider.GetUtcNow(), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogRecordFailed(logger, id, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Delivery result of subscription {SubscriptionId} was not recorded")]
    private static partial void LogRecordFailed(ILogger logger, Guid subscriptionId, Exception exception);
}
