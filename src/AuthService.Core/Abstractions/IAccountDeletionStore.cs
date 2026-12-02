using AuthService.Domain.AccountDeletion;

namespace AuthService.Core.Abstractions;

/// <summary>Чем кончилась попытка отменить запрос на удаление.</summary>
public enum AccountDeletionCancelResult
{
    /// <summary>Отменён.</summary>
    Cancelled,

    /// <summary>Ожидающего запроса нет (не было, уже отменён, выполнен или остановлен).</summary>
    NotPending,

    /// <summary>Срок вышел, и фоновый обработчик уже удаляет аккаунт (держит аренду или прошёл точку невозврата): отменить поздно.</summary>
    InProgress,
}

/// <summary>
/// Запросы на удаление аккаунта (таблица auth.account_deletion_requests, 15.3). Каждый переход состояния — одно атомарное обновление с условием
/// на прежнее состояние; взятие в работу — <c>FOR UPDATE SKIP LOCKED</c> с арендой, как у очереди доставки: несколько экземпляров сервиса не берут
/// один запрос дважды.
/// </summary>
public interface IAccountDeletionStore
{
    /// <summary>Ожидающий запрос человека или null.</summary>
    Task<AccountDeletionRequest?> FindPendingAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Самый новый запрос человека в любом состоянии или null.</summary>
    Task<AccountDeletionRequest?> FindLatestAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Добавить. false — у человека уже есть ожидающий запрос (уникальный индекс, гонка двух запросов).</summary>
    Task<bool> AddAsync(AccountDeletionRequest request, CancellationToken cancellationToken);

    /// <summary>Ожидает → отменён, если запрос не держит обработчик (аренда) и не начал удаление (<see cref="AccountDeletionRequest.StartedAt"/>).</summary>
    Task<AccountDeletionCancelResult> TryCancelAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Взять до <paramref name="batchSize"/> ожидающих запросов, срок которых вышел и которые никто не держит; взятые держатся
    /// <paramref name="lease"/>: не успели закончить (экземпляр упал) — по истечении возьмёт любой.
    /// </summary>
    Task<IReadOnlyList<AccountDeletionRequest>> ClaimDueAsync(int batchSize, TimeSpan lease, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Ожидает → выполнен. false — запрос уже не ожидает (его закончил другой экземпляр).</summary>
    Task<bool> TryCompleteAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Ожидает → остановлен: к сроку человек последний админ приложений <paramref name="apps"/>. false — запрос уже не ожидает.</summary>
    Task<bool> TryBlockAsync(Guid id, IReadOnlyList<string> apps, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Продлить аренду до <paramref name="until"/> одним условным обновлением: запрос ещё ожидает и им владеет взявший (<paramref name="attempt"/> — номер
    /// взятия, <see cref="AccountDeletionRequest.Attempts"/>). false — запрос отменён, закончен или перехвачен другой репликой: ничего не делать.
    /// </summary>
    Task<bool> TryExtendLeaseAsync(Guid id, int attempt, DateTimeOffset until, CancellationToken cancellationToken);

    /// <summary>
    /// Точка невозврата: продлить аренду (как <see cref="TryExtendLeaseAsync"/>) и запомнить <see cref="AccountDeletionRequest.StartedAt"/> — с этого момента
    /// отмена невозможна. Один атомарный UPDATE: либо отмена выиграла (false, не удалять), либо удаление.
    /// </summary>
    Task<bool> TryBeginDeletionAsync(Guid id, int attempt, DateTimeOffset until, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Вернуть взятый запрос в очередь (сбой Keycloak или базы): следующий круг попробует снова, но не раньше <paramref name="retryAt"/> (null — сразу).
    /// Применяется, только если запросом всё ещё владеет взявший (<paramref name="attempt"/>).
    /// </summary>
    Task ReleaseAsync(Guid id, int attempt, DateTimeOffset? retryAt, CancellationToken cancellationToken);

    /// <summary>
    /// Взять общую блокировку «удаление админов»: проверка «последний админ» и удаление пользователя идут строго по одному на весь сервис, иначе два
    /// последних админа на разных репликах каждый увидит в другом «не последнего» и удалятся оба. null — блокировку держит другой: запрос вернуть в очередь.
    /// Блокировку держит соединение этого хранилища; освободить — <see cref="IAsyncDisposable.DisposeAsync"/>.
    /// </summary>
    Task<IAsyncDisposable?> TryLockAdminDeletionAsync(CancellationToken cancellationToken);
    /// <summary>
    /// Срок хранения (15.4): удалить не больше <paramref name="batchSize"/> запросов в конечных статусах: завершённые и отменённые — завершённые до
    /// <paramref name="finishedBefore"/>, остановленные (человек последний админ) — до <paramref name="blockedBefore"/>. Ожидающие не трогаются.
    /// Возвращает, сколько удалено.
    /// </summary>
    Task<int> PurgeFinishedAsync(DateTimeOffset finishedBefore, DateTimeOffset blockedBefore, int batchSize, CancellationToken cancellationToken);
}
