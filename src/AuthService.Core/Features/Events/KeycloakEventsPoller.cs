using System.Globalization;
using AuthService.Core.Abstractions;
using AuthService.Domain.Events;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace AuthService.Core.Features.Events;

/// <summary>
/// События Keycloak для подписчиков (14.2): пользователь создан, удалён, сменил почту. Это происходит в Keycloak (вход по коду, регистрация, консоль, «Удалить
/// аккаунт»), а не через сервис, поэтому сервис узнаёт о них из журнала событий Keycloak: опрашивает его (<see cref="EventsOptions.KeycloakPollSeconds"/>)
/// и кладёт новое в очередь доставки. Опрос, а не плагин-слушатель в Keycloak, потому что журнал уже включён в realm, переживает остановку сервиса (первый
/// же опрос после запуска подбирает пропущенное) и не добавляет в Keycloak код, который надо поддерживать при каждом обновлении.
/// Повторов нет за счёт отпечатка события (<see cref="IExternalEventStore.RecordAsync"/>): перекрывающиеся опросы, два экземпляра сервиса и повтор после сбоя
/// не создают второго события. Цена — задержка до интервала опроса и хранение журнала событий в Keycloak (<c>eventsExpiration</c>): событие, которое Keycloak
/// успел стереть до опроса, потеряно (по умолчанию журнал хранится дни, а опрос идёт секунды).
/// Первый запуск не поднимает прошлое: опрос начинается с «сейчас», старые события подписчикам не рассылаются.
/// </summary>
public sealed partial class KeycloakEventsPoller(
    IServiceScopeFactory scopes,
    IOptions<EventsOptions> options,
    TimeProvider time,
    ILogger<KeycloakEventsPoller> logger) : BackgroundService
{
    private const int PAGE_SIZE = 100;
    private static readonly string[] _userEventTypes = ["REGISTER", "UPDATE_EMAIL", "DELETE_ACCOUNT"];
    private static readonly string[] _adminOperations = ["CREATE", "DELETE"];
    private static readonly TimeSpan _cleanupEvery = TimeSpan.FromHours(1);

    private readonly EventsOptions _options = options.Value;
    private DateTimeOffset _cleanupAt = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.KeycloakPollSeconds <= 0)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                int found = await PollOnceAsync(stoppingToken);
                AuthMetrics.KeycloakEventsPolled("ok");
                if (found > 0)
                {
                    AuthMetrics.KeycloakEventsPolled("new", found);
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // Keycloak или база недоступны: не падаем, следующий опрос перечитает то же (отпечатки не дадут продублировать).
                AuthMetrics.KeycloakEventsPolled("error");
                LogPollFailed(logger, exception);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            await Task.Delay(TimeSpan.FromSeconds(_options.KeycloakPollSeconds), time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>Один опрос; возвращает, сколько новых событий с подписчиками найдено. Ошибка источника или базы — исключение (позиция не сдвигается).</summary>
    public async Task<int> PollOnceAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        IExternalEventStore store = scope.ServiceProvider.GetRequiredService<IExternalEventStore>();
        DateTimeOffset now = time.GetUtcNow();

        DateTimeOffset? cursor = await store.GetCursorAsync(ExternalEventCursor.KEYCLOAK, cancellationToken);
        if (cursor is null)
        {
            await store.SetCursorAsync(ExternalEventCursor.KEYCLOAK, now, cancellationToken);
            return 0;
        }

        DateTimeOffset since = cursor.Value - TimeSpan.FromMinutes(Math.Max(1, _options.KeycloakOverlapMinutes));
        IIdentityAdmin admin = scope.ServiceProvider.GetRequiredService<IIdentityAdmin>();
        UserEvents factory = scope.ServiceProvider.GetRequiredService<UserEvents>();

        List<Candidate> candidates = [];
        candidates.AddRange(await ReadUserEventsAsync(admin, since, cancellationToken));
        candidates.AddRange(await ReadAdminEventsAsync(admin, since, cancellationToken));

        int created = 0;
        foreach (Candidate candidate in candidates.OrderBy(found => found.Time))
        {
            IReadOnlyList<OutboxEvent> events = await factory.BuildAsync(candidate.Type, candidate.UserId, null, candidate.Data, candidate.Time, cancellationToken);
            if (await store.RecordAsync(candidate.Fingerprint, candidate.Time, events, cancellationToken) && events.Count > 0)
            {
                created++;
            }
        }

        if (candidates.Count > 0)
        {
            DateTimeOffset latest = candidates.Max(found => found.Time);
            if (latest > cursor.Value)
            {
                await store.SetCursorAsync(ExternalEventCursor.KEYCLOAK, latest, cancellationToken);
            }
        }

        if (now - _cleanupAt >= _cleanupEvery)
        {
            _cleanupAt = now;
            await store.PurgeAsync(now - TimeSpan.FromDays(Math.Max(1, _options.ProcessedRetentionDays)), cancellationToken);
        }

        return created;
    }

    private async Task<List<Candidate>> ReadUserEventsAsync(IIdentityAdmin admin, DateTimeOffset since, CancellationToken cancellationToken)
    {
        List<Candidate> found = [];
        for (int page = 0; page < Math.Max(1, _options.KeycloakMaxPages); page++)
        {
            Result<IReadOnlyList<LoginEvent>, Error> events = await admin.GetLoginEventsAsync(null, _userEventTypes, page * PAGE_SIZE, PAGE_SIZE, cancellationToken);
            if (events.IsFailure)
            {
                throw new InvalidOperationException("Keycloak did not return user events: " + events.Error.GetMessage());
            }

            foreach (LoginEvent loginEvent in events.Value.Where(candidate => candidate.Time >= since && candidate.UserId is not null))
            {
                Guid userId = loginEvent.UserId!.Value;
                switch (loginEvent.Type)
                {
                    case "REGISTER":
                        found.Add(new Candidate($"created:{userId:N}", EventTypes.USER_CREATED, userId, loginEvent.Time, new { source = "keycloak", clientId = loginEvent.ClientId }));
                        break;
                    case "DELETE_ACCOUNT":
                        found.Add(new Candidate(UserEvents.DeletedFingerprint(userId), EventTypes.USER_DELETED, userId, loginEvent.Time, new { source = "keycloak" }));
                        break;
                    case "UPDATE_EMAIL":
                        found.Add(new Candidate(
                            $"email:{userId:N}:{loginEvent.Time.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)}",
                            EventTypes.USER_EMAIL_CHANGED,
                            userId,
                            loginEvent.Time,
                            new { email = new { old = Detail(loginEvent, "previous_email"), @new = Detail(loginEvent, "updated_email") } }));
                        break;
                    default:
                        break;
                }
            }

            // Новые сверху: страница короче полной или уже дошли до старого — дальше читать нечего.
            if (events.Value.Count < PAGE_SIZE || events.Value[^1].Time < since)
            {
                break;
            }
        }

        return found;
    }

    private async Task<List<Candidate>> ReadAdminEventsAsync(IIdentityAdmin admin, DateTimeOffset since, CancellationToken cancellationToken)
    {
        List<Candidate> found = [];
        for (int page = 0; page < Math.Max(1, _options.KeycloakMaxPages); page++)
        {
            Result<IReadOnlyList<AdminEvent>, Error> events = await admin.GetAdminEventsAsync(["USER"], _adminOperations, page * PAGE_SIZE, PAGE_SIZE, cancellationToken);
            if (events.IsFailure)
            {
                throw new InvalidOperationException("Keycloak did not return admin events: " + events.Error.GetMessage());
            }

            foreach (AdminEvent adminEvent in events.Value.Where(candidate => candidate.Time >= since))
            {
                if (UserOf(adminEvent.ResourcePath) is not { } userId)
                {
                    continue; // не сам пользователь (users/{id}/role-mappings…)
                }

                if (string.Equals(adminEvent.OperationType, "CREATE", StringComparison.Ordinal))
                {
                    found.Add(new Candidate($"created:{userId:N}", EventTypes.USER_CREATED, userId, adminEvent.Time, new { source = "keycloak" }));
                }
                else if (string.Equals(adminEvent.OperationType, "DELETE", StringComparison.Ordinal))
                {
                    found.Add(new Candidate(UserEvents.DeletedFingerprint(userId), EventTypes.USER_DELETED, userId, adminEvent.Time, new { source = "keycloak" }));
                }
            }

            if (events.Value.Count < PAGE_SIZE || events.Value[^1].Time < since)
            {
                break;
            }
        }

        return found;
    }

    // users/{id} — сам пользователь; всё глубже (users/{id}/groups/…) — другое.
    private static Guid? UserOf(string resourcePath)
    {
        string[] parts = resourcePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts is ["users", { } id] && Guid.TryParse(id, out Guid userId) ? userId : null;
    }

    private static string? Detail(LoginEvent loginEvent, string key) =>
        loginEvent.Details is not null && loginEvent.Details.TryGetValue(key, out string? value) ? value : null;

    private sealed record Candidate(string Fingerprint, string Type, Guid UserId, DateTimeOffset Time, object Data);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Polling Keycloak events failed; will retry")]
    private static partial void LogPollFailed(ILogger logger, Exception exception);
}
