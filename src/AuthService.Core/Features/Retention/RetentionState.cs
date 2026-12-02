namespace AuthService.Core.Features.Retention;

/// <summary>Последняя очистка вида данных: когда была, сколько удалила, сколько всего с запуска процесса.</summary>
public sealed record RetentionRun(DateTimeOffset LastRunAt, int LastDeleted, long TotalDeleted);

/// <summary>
/// Что очистка уже сделала — в памяти процесса (реплика видит свои запуски; после перезапуска пусто). Для таблицы «Хранение данных»:
/// «когда последний раз чистили и сколько удалили». Постоянной истории нет намеренно: счёт — в метрике, подробности — в журнале сервиса.
/// </summary>
public sealed class RetentionState
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, RetentionRun> _runs = new(StringComparer.Ordinal);

    public void Record(string kind, DateTimeOffset at, int deleted)
    {
        lock (_lock)
        {
            long total = _runs.TryGetValue(kind, out RetentionRun? previous) ? previous.TotalDeleted : 0;
            _runs[kind] = new RetentionRun(at, deleted, total + deleted);
        }
    }

    public RetentionRun? Get(string kind)
    {
        lock (_lock)
        {
            return _runs.GetValueOrDefault(kind);
        }
    }
}
