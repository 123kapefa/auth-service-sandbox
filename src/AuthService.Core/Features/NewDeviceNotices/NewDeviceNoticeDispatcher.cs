using System.Collections.Concurrent;
using AuthService.Core.Features.Auth.ReturnUrls;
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
    ReturnUrlValidator returnUrls,
    TimeProvider timeProvider,
    ILogger<NewDeviceNoticeDispatcher> logger)
{
    public static readonly TimeSpan TIMEOUT = TimeSpan.FromSeconds(30);

    /// <summary>Путь страницы «Устройства» в кабинете.</summary>
    public const string DEVICES_PATH = "/account/devices";

    private readonly ConcurrentDictionary<Task, byte> _running = new();

    /// <summary>
    /// Ссылка на «Устройства». База — Notifications:PublicBaseUrl; не задана — адрес запроса, но только если он есть в ReturnUrls:AllowedOrigins: заголовок Host
    /// присылает клиент, и подставленный им чужой домен не должен попасть в письмо человеку. Надёжной базы нет — null (письмо без ссылки).
    /// </summary>
    public string? DevicesLink(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string? configured = options.Value.PublicBaseUrl;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.Trim().TrimEnd('/') + DEVICES_PATH;
        }

        string origin = $"{request.Scheme}://{request.Host}";
        return Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri) && returnUrls.IsAllowedOrigin(uri) ? origin + DEVICES_PATH : null;
    }

    /// <summary>Поставить проверку входа в фон. В проекте выключено (Notifications:NewDeviceMaxPerDay = 0) — ничего не делает.</summary>
    public void Schedule(Guid userId, string sessionId, string? userAgent, string? place, string? link)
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
