using System.Collections.Concurrent;
using AuthService.Core;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace AuthService.Infrastructure.Keycloak;

/// <summary>
/// Кто сообщает остальным репликам сервиса, что каталог приложения изменился (13.7). В одном процессе — <see cref="InProcessCatalogChanges"/>;
/// между репликами — Redis (pub/sub), его подставляет сервис. Сообщение — только код приложения (client_id): в нём нет ни данных людей, ни прав.
/// </summary>
public interface ICatalogChanges
{
    /// <summary>Каталог приложения изменён здесь: сообщить остальным (не ждать и не падать, если связи нет).</summary>
    void Publish(string clientId);

    /// <summary>Каталог приложения изменён где-то ещё (или здесь): сбросить кэш.</summary>
    void Subscribe(Action<string> onChanged);
}

/// <summary>Без связи между репликами: сообщения слушает тот же процесс. Тесты и запуск без Redis; между репликами держит срок кэша.</summary>
public sealed class InProcessCatalogChanges : ICatalogChanges
{
    private readonly ConcurrentQueue<Action<string>> _handlers = new();

    public void Publish(string clientId)
    {
        foreach (Action<string> handler in _handlers)
        {
            handler(clientId);
        }
    }

    public void Subscribe(Action<string> onChanged) => _handlers.Enqueue(onChanged);
}

/// <summary>
/// Каталог приложения (13.7): то, что читается из Keycloak на каждый запрос проверки доступа и почти не меняется, — UUID клиента по его client_id,
/// список ролей и прав приложения, состав роли. На один запрос проверки доступа это 5 из 8 обращений к Admin API; пользователь и его роли
/// (меняются в любой момент: блокировка, выдача роли) не кэшируются никогда.
/// <para>
/// Срок короткий (<c>Keycloak:CatalogCacheSeconds</c>, 30 с; 0 — выключен). Изменение каталога через этот сервис (создать, изменить, удалить роль или право,
/// сменить состав) сбрасывает кэш приложения сразу — здесь и, через <see cref="ICatalogChanges"/>, на остальных репликах. Изменение в обход сервиса
/// (консоль Keycloak, скрипты) видно через срок. Ошибки не кэшируются: только что созданное приложение появляется сразу.
/// </para>
/// Гонка «чтение началось до записи, закончилось после сброса» не оставляет в кэше старое: у приложения есть поколение (таблица фиксированного размера),
/// результат, прочитанный при другом поколении, в кэш не кладётся, а положенный и затем сброшенный убирается. Решения о правах (выдача ролей, правка состава,
/// разбор объявленного каталога) читают каталог мимо кэша (<c>…FreshAsync</c>).
/// </summary>
internal sealed class AppCatalogCache
{
    private const int SWEEP_ABOVE = 2048;

    // Поколения — фиксированная таблица, а не словарь по client_id: сообщения канала приходят от Redis, и любой, кто может в него писать, иначе раздувал бы память
    // каждой реплики миллионами разных строк. Два приложения в одной ячейке — лишний пропуск кэширования при изменении одного из них, не ошибка.
    private const int GENERATION_SLOTS = 256;

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly long[] _generations = new long[GENERATION_SLOTS];
    private readonly TimeSpan _lifetime;
    private readonly TimeProvider _time;
    private readonly ICatalogChanges _changes;
    private readonly ILogger<AppCatalogCache> _logger;

    public AppCatalogCache(IOptions<KeycloakOptions> options, TimeProvider time, ICatalogChanges changes, ILogger<AppCatalogCache> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _lifetime = TimeSpan.FromSeconds(Math.Max(0, options.Value.CatalogCacheSeconds));
        _time = time;
        _changes = changes;
        _logger = logger;
        // Изменения, о которых сообщили другие реплики (или мы сами: сброс повторится, он дешёвый).
        _changes.Subscribe(Invalidate);
    }

    public bool Enabled => _lifetime > TimeSpan.Zero;

    /// <summary>Значение из кэша или из <paramref name="load"/>; ошибка загрузки в кэш не попадает.</summary>
    public async Task<Result<T, Error>> GetOrLoadAsync<T>(string clientId, string key, Func<Task<Result<T, Error>>> load)
    {
        ArgumentNullException.ThrowIfNull(load);
        if (!Enabled)
        {
            return await load();
        }

        string id = clientId + "\u0000" + key;
        DateTimeOffset now = _time.GetUtcNow();
        if (_entries.TryGetValue(id, out Entry? entry) && entry.Expires > now)
        {
            AuthMetrics.CatalogCache("hit");
            return Result.Success<T, Error>((T)entry.Value);
        }

        AuthMetrics.CatalogCache("miss");
        long generation = Generation(clientId);
        Result<T, Error> loaded = await load();
        if (loaded.IsFailure)
        {
            return loaded;
        }

        if (Generation(clientId) != generation)
        {
            // Каталог менялся, пока читали: прочитанное может быть старым — отдаём, но не запоминаем.
            AuthMetrics.CatalogCache("skipped");
            return loaded;
        }

        _entries[id] = new Entry(loaded.Value!, now + _lifetime);
        if (Generation(clientId) != generation)
        {
            // Сброс пришёл между проверкой и записью: убираем только что положенное, оно могло быть прочитано до изменения.
            _entries.TryRemove(new KeyValuePair<string, Entry>(id, _entries[id]));
            AuthMetrics.CatalogCache("skipped");
            return loaded;
        }

        if (_entries.Count > SWEEP_ABOVE)
        {
            Sweep(now);
        }

        return loaded;
    }

    /// <summary>Каталог приложения изменён этим сервисом: сбросить здесь и сообщить остальным репликам.</summary>
    public void Changed(string clientId)
    {
        Invalidate(clientId);
        try
        {
            _changes.Publish(clientId);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Нет связи с репликами: они увидят изменение через срок кэша. Запись роли от этого не должна падать.
            LogPublishFailed(_logger, exception);
        }
    }

    /// <summary>Сбросить всё, что известно о приложении (по сообщению этой или другой реплики).</summary>
    public void Invalidate(string clientId)
    {
        Interlocked.Increment(ref _generations[Slot(clientId)]);
        string prefix = clientId + "\u0000";
        foreach (string id in _entries.Keys.Where(id => id.StartsWith(prefix, StringComparison.Ordinal)))
        {
            _entries.TryRemove(id, out _);
        }

        AuthMetrics.CatalogCache("invalidated");
    }

    private long Generation(string clientId) => Interlocked.Read(ref _generations[Slot(clientId)]);

    private static int Slot(string clientId) => (int)((uint)StringComparer.Ordinal.GetHashCode(clientId) % GENERATION_SLOTS);

    private void Sweep(DateTimeOffset now)
    {
        // Удаляется ровно та запись, что просрочена: свежая, положенная в это время, остаётся.
        foreach (KeyValuePair<string, Entry> pair in _entries.Where(pair => pair.Value.Expires <= now))
        {
            _entries.TryRemove(pair);
        }
    }

    private static readonly Action<ILogger, Exception?> LogPublishFailed =
        LoggerMessage.Define(LogLevel.Warning, new EventId(1, "CatalogChangePublishFailed"),
            "Не удалось сообщить другим репликам об изменении каталога приложения: они увидят его через срок кэша.");

    private sealed record Entry(object Value, DateTimeOffset Expires);
}
