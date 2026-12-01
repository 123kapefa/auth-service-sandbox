using System.Security.Cryptography;
using System.Text.RegularExpressions;
using AuthService.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuthService.Core.Features.Outbox;

/// <summary>
/// Фоновая доставка очереди (14.1): берёт сообщения из хранилища, отдаёт их получателям (<see cref="IOutboxHandler"/>), отмечает результат.
/// Не вышло — следующая попытка через растущую паузу; после <see cref="OutboxOptions.MaxAttempts"/> попыток сообщение «мёртвое» и порядок его не ждёт.
/// Экземпляров сервиса может быть несколько: каждое сообщение берёт один (аренда), сообщения одного ключа идут строго по порядку.
/// Получателей нет (событий пока никто не принимает) — сообщения лежат в очереди, пока получатель не появится.
/// </summary>
public sealed partial class OutboxDispatcher(
    IServiceScopeFactory scopes,
    IEnumerable<IOutboxHandler> handlers,
    IOptions<OutboxOptions> options,
    TimeProvider time,
    IOutboxObserver observer,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    private static readonly TimeSpan _stateEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _cleanupEvery = TimeSpan.FromHours(1);

    private readonly IReadOnlyList<IOutboxHandler> _handlers = [.. handlers];
    private readonly OutboxOptions _options = options.Value;
    private DateTimeOffset _stateAt = DateTimeOffset.MinValue;
    private DateTimeOffset _cleanupAt = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            int delivered = 0;
            try
            {
                delivered = await DispatchOnceAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // База недоступна и т. п.: не падаем, пробуем на следующем круге. Отмена, не связанная с остановкой сервиса (таймаут получателя),
                // — тоже просто сбой круга, а не повод остановить доставку.
                LogLoopFailed(logger, exception);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (delivered == 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, _options.PollSeconds)), time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    /// <summary>Один круг: взять пачку и доставить по одному; возвращает, сколько сообщений обработано (удачно или нет).</summary>
    public async Task<int> DispatchOnceAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        IOutboxStore store = scope.ServiceProvider.GetRequiredService<IOutboxStore>();
        DateTimeOffset now = time.GetUtcNow();
        await PublishStateAsync(store, now, cancellationToken);

        if (_handlers.Count == 0)
        {
            return 0;
        }

        TimeSpan lease = TimeSpan.FromSeconds(Math.Max(1, _options.LeaseSeconds));
        IReadOnlyList<OutboxDelivery> batch = await store.ClaimAsync(Math.Max(1, _options.BatchSize), lease, _options.MaxAttempts, now, cancellationToken);
        int processed = 0;
        try
        {
            for (; processed < batch.Count; processed++)
            {
                OutboxDelivery message = batch[processed];
                // Пачка идёт по одному: аренда хвоста не должна истечь, пока доставляются головные сообщения. Потеряли аренду — сообщением уже владеет другой.
                if (processed > 0 && !await store.RenewLeaseAsync(message.Id, message.Attempt, lease, time.GetUtcNow(), cancellationToken))
                {
                    continue;
                }

                await DeliverAsync(store, message, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Остановка сервиса: непрочитанное возвращаем в очередь сразу (не ждать аренду) и без траты попытки.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            for (int i = processed; i < batch.Count; i++)
            {
                await ReleaseQuietlyAsync(store, batch[i], cleanup.Token);
            }

            throw;
        }

        return batch.Count;
    }

    private async Task DeliverAsync(IOutboxStore store, OutboxDelivery message, CancellationToken cancellationToken)
    {
        try
        {
            foreach (IOutboxHandler handler in _handlers)
            {
                await handler.DeliverAsync(message, cancellationToken);
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Любое исключение получателя (в том числе таймаут — отмена, не связанная с остановкой сервиса) — сбой доставки: повторим позже.
            await MarkFailedQuietlyAsync(store, message, exception, cancellationToken);
            return;
        }

        try
        {
            if (await store.MarkDeliveredAsync(message.Id, message.Attempt, time.GetUtcNow(), cancellationToken))
            {
                AuthMetrics.OutboxResult("delivered");
            }
            else
            {
                LogLeaseLost(logger, message.Id, message.Type);
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Доставили, а записать не вышло (сбой базы): сообщение придёт получателю снова после аренды — он отбросит повтор по Id. Остальная пачка не страдает.
            LogMarkFailed(logger, message.Id, exception);
        }
    }

    private async Task MarkFailedQuietlyAsync(IOutboxStore store, OutboxDelivery message, Exception exception, CancellationToken cancellationToken)
    {
        bool dead = message.Attempt >= _options.MaxAttempts;
        DateTimeOffset now = time.GetUtcNow();
        try
        {
            await store.MarkFailedAsync(message.Id, message.Attempt, Describe(exception), now + Backoff(message.Attempt), dead, now, cancellationToken);
            AuthMetrics.OutboxResult(dead ? "dead" : "retry");
            LogDeliveryFailed(logger, message.Id, message.Type, message.Attempt, dead, exception);
        }
        catch (Exception markException) when (!cancellationToken.IsCancellationRequested)
        {
            LogMarkFailed(logger, message.Id, markException);
        }
    }

    private async Task ReleaseQuietlyAsync(IOutboxStore store, OutboxDelivery message, CancellationToken cancellationToken)
    {
        try
        {
            await store.ReleaseAsync(message.Id, message.Attempt, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogMarkFailed(logger, message.Id, exception);
        }
        catch (OperationCanceledException)
        {
            // Не успели вернуть — сообщение вернётся по истечении аренды.
        }
    }

    /// <summary>Пауза перед следующей попыткой: начальная, удваивается, не больше предела, ±20 % разброса (чтобы повторы не шли общей волной).</summary>
    public TimeSpan Backoff(int attempt)
    {
        double seconds = Math.Min(
            Math.Max(1, _options.MaxBackoffSeconds),
            Math.Max(1, _options.InitialBackoffSeconds) * Math.Pow(2, Math.Min(Math.Max(attempt, 1) - 1, 30)));
        // Разброс — не про безопасность, но анализатор не отличает; криптогенератор здесь дёшев.
        return TimeSpan.FromSeconds(seconds * (0.8 + (RandomNumberGenerator.GetInt32(0, 401) / 1000.0)));
    }

    private async Task PublishStateAsync(IOutboxStore store, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (now - _stateAt >= _stateEvery)
        {
            _stateAt = now;
            observer.Updated(await store.StateAsync(now, cancellationToken));
        }

        if (now - _cleanupAt >= _cleanupEvery)
        {
            _cleanupAt = now;
            await store.PurgeAsync(
                now - TimeSpan.FromDays(Math.Max(1, _options.RetentionDays)), now - TimeSpan.FromDays(Math.Max(1, _options.DeadRetentionDays)), cancellationToken);
        }
    }

    // В ошибке получателя может быть адрес вебхука с токеном в строке запроса: в базу идёт тип исключения и сообщение без строк запроса адресов.
    private static string Describe(Exception exception)
    {
        string message = UrlQuery().Replace(exception.Message, "${url}");
        string text = $"{exception.GetType().Name}: {message}";
        return text.Length <= 1000 ? text : text[..1000];
    }

    [GeneratedRegex(@"(?<url>https?://[^\s?#]+)[^\s]*", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 200)]
    private static partial Regex UrlQuery();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} ({Type}) was not delivered, attempt {Attempt}, dead: {Dead}")]
    private static partial void LogDeliveryFailed(ILogger logger, Guid messageId, string type, int attempt, bool dead, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} was delivered or processed, but the result was not recorded: it will be redelivered after the lease")]
    private static partial void LogMarkFailed(ILogger logger, Guid messageId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} ({Type}): lease was lost to another instance, result ignored")]
    private static partial void LogLeaseLost(ILogger logger, Guid messageId, string type);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox dispatch loop failed")]
    private static partial void LogLoopFailed(ILogger logger, Exception exception);
}

/// <summary>Наблюдатель по умолчанию: никуда не сообщает (метрики подключает сервис).</summary>
public sealed class NoOutboxObserver : IOutboxObserver
{
    public void Updated(OutboxState state)
    {
    }
}
