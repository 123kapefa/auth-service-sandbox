using System.Text.Json;
using AuthService.Core.Abstractions;
using AuthService.Domain.Events;
using Microsoft.Extensions.Logging;

namespace AuthService.Core.Features.Events;

/// <summary>
/// Строит события пользователя и доступа для очереди доставки (14.2): по сообщению на каждую подходящую подписку. Раскладка по подпискам делается при записи,
/// а не при доставке: у каждой подписки своя очередь, свои повторы и свой порядок (ключ — подписка и пользователь), медленный получатель не мешает остальным.
/// События кладутся в очередь вместе с записью журнала в одной транзакции (<see cref="IAuditLog.RecordAsync(Domain.AuditLog.AuditEntry, IReadOnlyList{OutboxEvent}, CancellationToken)"/>).
/// </summary>
public sealed partial class UserEvents(IEventSubscriptionStore store, TimeProvider timeProvider, ILogger<UserEvents> logger)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// События для действия, которое уже выполнено. Сбой чтения подписок не должен ронять действие (человек уже заблокирован в Keycloak): он уходит в лог и метрику,
    /// а события не создаются — так же «по возможности» работает и запись журнала.
    /// </summary>
    public async Task<IReadOnlyList<OutboxEvent>> TryBuildAsync(
        string type, Guid userId, string? app, object data, CancellationToken cancellationToken)
    {
        try
        {
            return await BuildAsync(type, userId, app, data, timeProvider.GetUtcNow(), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AuthMetrics.EventsNotQueued();
            LogNotQueued(logger, type, userId, exception);
            return [];
        }
    }

    /// <summary>
    /// Отпечаток события «пользователь удалён»: один на пользователя, и общий у всех, кто о нём узнаёт, — опроса журнала Keycloak и удаления аккаунта самим
    /// человеком (15.3). Кто занял отпечаток первым, тот и ставит событие в очередь, остальные — нет: подписчик получает <c>user.deleted</c> один раз.
    /// </summary>
    public static string DeletedFingerprint(Guid userId) => $"deleted:{userId:N}";

    /// <summary>События по подпискам, которым подходит тип и приложение (null — аккаунт целиком). Сбой чтения подписок — исключение.</summary>
    public async Task<IReadOnlyList<OutboxEvent>> BuildAsync(
        string type, Guid userId, string? app, object data, DateTimeOffset occurredAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);

        IReadOnlyList<EventSubscription> subscriptions = await store.ListEnabledAsync(cancellationToken);
        List<OutboxEvent> events = [];
        foreach (EventSubscription subscription in subscriptions.Where(found => found.Matches(type, app)))
        {
            string payload = JsonSerializer.Serialize(
                new EventPayload(subscription.Id, type, occurredAt, userId, app, data), _json);
            events.Add(new OutboxEvent(type, $"{subscription.Id:N}:{userId:N}", payload));
        }

        return events;
    }

    /// <summary>То, что лежит в очереди: подписка и содержимое события без номера (номер — id сообщения очереди, он один на все повторы).</summary>
    internal sealed record EventPayload(Guid SubscriptionId, string Type, DateTimeOffset OccurredAt, Guid UserId, string? App, object Data);

    [LoggerMessage(Level = LogLevel.Error, Message = "Events {Type} of user {UserId} were not queued")]
    private static partial void LogNotQueued(ILogger logger, string type, Guid userId, Exception exception);
}
