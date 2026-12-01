using AuthService.Domain.AccountDeletion;

namespace AuthService.Core.Abstractions;

/// <summary>Чем кончилась попытка отменить запрос на удаление.</summary>
public enum AccountDeletionCancelResult
{
    /// <summary>Отменён.</summary>
    Cancelled,

    /// <summary>Ожидающего запроса нет (не было, уже отменён, выполнен или остановлен).</summary>
    NotPending,

    /// <summary>Срок вышел, и фоновый обработчик уже удаляет аккаунт: отменить поздно.</summary>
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

    /// <summary>Ожидает → отменён, если запрос ещё не взят в работу.</summary>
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

    /// <summary>Вернуть взятый запрос в очередь (сбой Keycloak или базы): следующий круг попробует снова.</summary>
    Task ReleaseAsync(Guid id, CancellationToken cancellationToken);
}
