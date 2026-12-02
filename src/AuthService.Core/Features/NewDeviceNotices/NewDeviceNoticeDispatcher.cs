using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuthService.Core.Features.NewDeviceNotices;

/// <summary>
/// Запускает <see cref="NewDeviceNotifier"/> в фоне, со своей областью служб: возврат человека со страницы входа не ждёт ни базы, ни сервера входа, ни почты,
/// а сбой уведомления его не ломает. Фон ограничен по времени (<see cref="TIMEOUT"/>); незавершённые отправки при остановке сервиса теряются — это допустимо
/// для уведомления. <see cref="WhenIdleAsync"/> нужен тестам и остановке.
/// </summary>
public sealed partial class NewDeviceNoticeDispatcher(
    IServiceScopeFactory scopes,
    IOptions<NewDeviceNoticeOptions> options,
    TimeProvider timeProvider,
    ILogger<NewDeviceNoticeDispatcher> logger)
{
    public static readonly TimeSpan TIMEOUT = TimeSpan.FromSeconds(30);

    /// <summary>Путь страницы «Устройства» в кабинете.</summary>
    public const string DEVICES_PATH = "/account/devices";

    private readonly ConcurrentDictionary<Task, byte> _running = new();

    /// <summary>Ссылка на «Устройства»: схема и хост — из запроса (за прокси их исправляют forwarded headers), как у адреса возврата со страницы входа.</summary>
    public static string DevicesLink(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return $"{request.Scheme}://{request.Host}{DEVICES_PATH}";
    }

    /// <summary>Поставить проверку входа в фон. В проекте выключено (Notifications:NewDeviceMaxPerDay = 0) — ничего не делает.</summary>
    public void Schedule(Guid userId, string sessionId, string? userAgent, string? place, string link)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        NewDeviceLogin login = new(userId, sessionId, userAgent, place, timeProvider.GetUtcNow(), link);
        Task task = Task.Run(() => RunAsync(login));
        _running[task] = 0;
        _ = task.ContinueWith(done => _running.TryRemove(done, out _), TaskScheduler.Default);
    }

    /// <summary>Дождаться всех поставленных в фон проверок.</summary>
    public Task WhenIdleAsync() => Task.WhenAll(_running.Keys);

    private async Task RunAsync(NewDeviceLogin login)
    {
        using CancellationTokenSource timeout = new(TIMEOUT);
        try
        {
            using IServiceScope scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<NewDeviceNotifier>().NotifyAsync(login, timeout.Token);
        }
        catch (Exception exception)
        {
            // Уведомитель ловит свои сбои сам; сюда доходит то, что вне его (область служб, отмена по времени).
            AuthMetrics.NewDeviceNotice(NewDeviceNotifier.Outcomes.FAILED);
            LogFailed(logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "New device notice was not processed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
