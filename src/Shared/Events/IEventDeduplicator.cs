using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace AuthService.Events;

/// <summary>
/// Защита от повторов: сервис доставляет «хотя бы раз», одно событие может прийти дважды (потерян ответ, перезапуск). Реализация по умолчанию помнит id в памяти
/// процесса; при нескольких экземплярах получателя подключите общее хранилище (своя реализация, зарегистрированная до <c>AddAuthServiceEvents</c>).
/// </summary>
public interface IEventDeduplicator
{
    /// <summary>Занять id события. false — оно уже обрабатывается или уже обработано: повтор.</summary>
    ValueTask<bool> TryBeginAsync(string eventId, CancellationToken cancellationToken);

    /// <summary>Обработка закончена успешно: помнить id до конца срока.</summary>
    ValueTask CompleteAsync(string eventId, CancellationToken cancellationToken);

    /// <summary>Обработка не удалась: освободить id, чтобы повторная доставка была принята.</summary>
    ValueTask ReleaseAsync(string eventId, CancellationToken cancellationToken);
}

/// <summary>Память процесса с истечением срока.</summary>
public sealed class InMemoryEventDeduplicator(IOptions<AuthServiceEventsOptions> options, TimeProvider timeProvider) : IEventDeduplicator
{
    private const int MAX_ENTRIES = 100_000;

    // Значение: до какого момента помним; MaxValue — ещё обрабатывается.
    private DateTimeOffset _purgedAt = DateTimeOffset.MinValue;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);

    public ValueTask<bool> TryBeginAsync(string eventId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        DateTimeOffset now = timeProvider.GetUtcNow();
        Purge(now);

        while (true)
        {
            if (_seen.TryAdd(eventId, DateTimeOffset.MaxValue))
            {
                return ValueTask.FromResult(true);
            }

            if (_seen.TryGetValue(eventId, out DateTimeOffset until) && until > now)
            {
                return ValueTask.FromResult(false);
            }

            // Срок вышел: убрать запись только если она та же, и занять заново.
            _seen.TryRemove(new KeyValuePair<string, DateTimeOffset>(eventId, until));
        }
    }

    public ValueTask CompleteAsync(string eventId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        _seen[eventId] = timeProvider.GetUtcNow().AddMinutes(Math.Max(1, options.Value.DeduplicationMinutes));
        return ValueTask.CompletedTask;
    }

    public ValueTask ReleaseAsync(string eventId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        _seen.TryRemove(eventId, out _);
        return ValueTask.CompletedTask;
    }

    private void Purge(DateTimeOffset now)
    {
        // Чистим не только при переполнении, но и раз в минуту: иначе устаревшие записи копятся до предела, а потом каждый вызов обходит весь словарь.
        if (_seen.Count < MAX_ENTRIES && now - _purgedAt < TimeSpan.FromMinutes(1))
        {
            return;
        }

        _purgedAt = now;

        foreach (KeyValuePair<string, DateTimeOffset> entry in _seen.Where(entry => entry.Value <= now))
        {
            _seen.TryRemove(entry);
        }
    }
}
