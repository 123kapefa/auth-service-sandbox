using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuthService.Core.Features.Retention;

/// <summary>
/// Фоновая очистка по срокам хранения (15.4): запускает <see cref="RetentionCleaner"/> сразу после старта и дальше раз в
/// <see cref="RetentionOptions.Interval"/> (по умолчанию час). Работает на каждой реплике: очистка идемпотентна, одновременные запуски делят строки.
/// Сбой круга (база недоступна) обработчик не останавливает. Выключается нулём в Retention:RunEveryMinutes (и RunEverySeconds).
/// </summary>
public sealed partial class RetentionWorker(
    IServiceScopeFactory scopes,
    IOptions<RetentionOptions> options,
    TimeProvider time,
    ILogger<RetentionWorker> logger) : BackgroundService
{
    private readonly RetentionOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.Interval is not { } interval)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // База недоступна и т. п.: не падаем, следующий круг повторит.
                LogLoopFailed(logger, exception);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            await Task.Delay(interval, time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>Один круг; возвращает, сколько удалено по видам.</summary>
    public async Task<IReadOnlyDictionary<string, int>> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<RetentionCleaner>().RunAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Очистка по срокам хранения: круг не удался, повторим на следующем.")]
    private static partial void LogLoopFailed(ILogger logger, Exception exception);
}
