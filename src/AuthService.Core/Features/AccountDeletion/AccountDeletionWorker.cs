using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuthService.Core.Features.AccountDeletion;

/// <summary>
/// Фоновое удаление аккаунтов по сроку (15.3): раз в <see cref="AccountDeletionOptions.PollSeconds"/> секунд берёт запросы, срок которых вышел, и отдаёт
/// <see cref="AccountDeletionProcessor"/>. Работает на каждой реплике сервиса: запрос берёт одна (блокировка в базе), сбой одного круга не останавливает
/// обработчик. 0 в <see cref="AccountDeletionOptions.PollSeconds"/> выключает его.
/// </summary>
public sealed partial class AccountDeletionWorker(
    IServiceScopeFactory scopes,
    IOptions<AccountDeletionOptions> options,
    TimeProvider time,
    ILogger<AccountDeletionWorker> logger) : BackgroundService
{
    private readonly AccountDeletionOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.PollSeconds <= 0)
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

            await Task.Delay(TimeSpan.FromSeconds(_options.PollSeconds), time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>Один круг; возвращает, сколько запросов взято.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AccountDeletionProcessor>().ProcessDueAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account deletion loop failed; will retry")]
    private static partial void LogLoopFailed(ILogger logger, Exception exception);
}
