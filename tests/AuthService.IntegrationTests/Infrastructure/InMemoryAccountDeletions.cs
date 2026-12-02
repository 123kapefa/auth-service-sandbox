using System.Reflection;
using AuthService.Core.Abstractions;
using AuthService.Domain.AccountDeletion;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>
/// Запросы на удаление аккаунта в памяти вместо Postgres. Каждый переход — под одной блокировкой, как один UPDATE с условием в базе; взятие в работу
/// с арендой — как <c>FOR UPDATE SKIP LOCKED</c>: два «экземпляра» не берут один запрос.
/// </summary>
public sealed class InMemoryAccountDeletions : IAccountDeletionStore
{
    private readonly Lock _lock = new();
    private readonly List<AccountDeletionRequest> _items = [];
    private bool _adminLocked;


    public IReadOnlyList<AccountDeletionRequest> Items
    {
        get
        {
            lock (_lock)
            {
                return [.. _items];
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _items.Clear();
        }
    }

    /// <summary>Сдвинуть срок запроса (тесту нужно «срок вышел» без ожидания 14 дней).</summary>
    public void SetScheduledAt(Guid userId, DateTimeOffset scheduledAt)
    {
        lock (_lock)
        {
            Set(_items.Single(item => item.UserId == userId && item.Status == AccountDeletionStatus.Pending), nameof(AccountDeletionRequest.ScheduledAt), scheduledAt);
        }
    }

    /// <summary>Состарить запрос: даты запроса, срока и завершения сдвигаются в прошлое — тесту нужен «завершён давно» без ожидания.</summary>
    public void Age(Guid id, TimeSpan by)
    {
        lock (_lock)
        {
            AccountDeletionRequest item = _items.Single(candidate => candidate.Id == id);
            Set(item, nameof(AccountDeletionRequest.RequestedAt), item.RequestedAt - by);
            Set(item, nameof(AccountDeletionRequest.ScheduledAt), item.ScheduledAt - by);
            Set(item, nameof(AccountDeletionRequest.FinishedAt), item.FinishedAt - by);
        }
    }

    public Task<int> PurgeFinishedAsync(DateTimeOffset finishedBefore, DateTimeOffset blockedBefore, int batchSize, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            AccountDeletionRequest[] expired =
            [
                .. _items
                    .Where(item =>
                        ((item.Status == AccountDeletionStatus.Completed || item.Status == AccountDeletionStatus.Cancelled)
                            && (item.FinishedAt ?? item.RequestedAt) < finishedBefore)
                        || (item.Status == AccountDeletionStatus.Blocked && (item.FinishedAt ?? item.RequestedAt) < blockedBefore))
                    .OrderBy(item => item.RequestedAt)
                    .Take(batchSize),
            ];
            foreach (AccountDeletionRequest item in expired)
            {
                _items.Remove(item);
            }

            return Task.FromResult(expired.Length);
        }
    }

    /// <summary>Снять паузу после сбоя (тесту нужен «следующий круг» без ожидания).</summary>
    public void ClearBackoff(Guid userId)
    {
        lock (_lock)
        {
            Set(_items.Single(item => item.UserId == userId && item.Status == AccountDeletionStatus.Pending), nameof(AccountDeletionRequest.NextAttemptAt), null);
        }
    }

    /// <summary>Аренда истекла (упавший экземпляр): запрос снова можно брать.</summary>
    public void ExpireLease(Guid userId)
    {
        lock (_lock)
        {
            Set(_items.Single(item => item.UserId == userId && item.Status == AccountDeletionStatus.Pending), nameof(AccountDeletionRequest.LockedUntil), null);
        }
    }

    public Task<AccountDeletionRequest?> FindPendingAsync(Guid userId, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult(_items.FirstOrDefault(item => item.UserId == userId && item.Status == AccountDeletionStatus.Pending));
        }
    }

    public Task<AccountDeletionRequest?> FindLatestAsync(Guid userId, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult(_items.Where(item => item.UserId == userId).OrderByDescending(item => item.RequestedAt).ThenByDescending(item => item.Id).FirstOrDefault());
        }
    }

    public Task<bool> AddAsync(AccountDeletionRequest request, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_items.Any(item => item.UserId == request.UserId && item.Status == AccountDeletionStatus.Pending))
            {
                return Task.FromResult(false);
            }

            _items.Add(request);
            return Task.FromResult(true);
        }
    }

    public Task<AccountDeletionCancelResult> TryCancelAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            AccountDeletionRequest? pending = _items.FirstOrDefault(item => item.UserId == userId && item.Status == AccountDeletionStatus.Pending);
            if (pending is null)
            {
                return Task.FromResult(AccountDeletionCancelResult.NotPending);
            }

            if (pending.StartedAt is not null || pending.LockedUntil > now)
            {
                return Task.FromResult(AccountDeletionCancelResult.InProgress);
            }

            Set(pending, nameof(AccountDeletionRequest.Status), AccountDeletionStatus.Cancelled);
            Set(pending, nameof(AccountDeletionRequest.FinishedAt), (DateTimeOffset?)now);
            return Task.FromResult(AccountDeletionCancelResult.Cancelled);
        }
    }

    public Task<IReadOnlyList<AccountDeletionRequest>> ClaimDueAsync(int batchSize, TimeSpan lease, DateTimeOffset now, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            AccountDeletionRequest[] due =
            [
                .. _items
                    .Where(item => item.Status == AccountDeletionStatus.Pending && item.ScheduledAt <= now && (item.LockedUntil is null || item.LockedUntil <= now)
                        && (item.NextAttemptAt is null || item.NextAttemptAt <= now))
                    .OrderBy(item => item.ScheduledAt)
                    .Take(batchSize),
            ];
            foreach (AccountDeletionRequest item in due)
            {
                Set(item, nameof(AccountDeletionRequest.LockedUntil), (DateTimeOffset?)(now + lease));
                Set(item, nameof(AccountDeletionRequest.Attempts), item.Attempts + 1);
            }

            return Task.FromResult<IReadOnlyList<AccountDeletionRequest>>(due);
        }
    }

    public Task<bool> TryCompleteAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken) =>
        Transition(id, item =>
        {
            Set(item, nameof(AccountDeletionRequest.Status), AccountDeletionStatus.Completed);
            Set(item, nameof(AccountDeletionRequest.FinishedAt), (DateTimeOffset?)now);
            Set(item, nameof(AccountDeletionRequest.LockedUntil), null);
        });

    public Task<bool> TryBlockAsync(Guid id, IReadOnlyList<string> apps, DateTimeOffset now, CancellationToken cancellationToken) =>
        Transition(id, item =>
        {
            Set(item, nameof(AccountDeletionRequest.Status), AccountDeletionStatus.Blocked);
            Set(item, nameof(AccountDeletionRequest.FinishedAt), (DateTimeOffset?)now);
            Set(item, nameof(AccountDeletionRequest.BlockedApps), apps);
            Set(item, nameof(AccountDeletionRequest.LockedUntil), null);
        });

    public Task<bool> TryExtendLeaseAsync(Guid id, int attempt, DateTimeOffset until, CancellationToken cancellationToken) =>
        Owned(id, attempt, item => Set(item, nameof(AccountDeletionRequest.LockedUntil), (DateTimeOffset?)until));

    public Task<bool> TryBeginDeletionAsync(Guid id, int attempt, DateTimeOffset until, DateTimeOffset now, CancellationToken cancellationToken) =>
        Owned(id, attempt, item =>
        {
            Set(item, nameof(AccountDeletionRequest.LockedUntil), (DateTimeOffset?)until);
            Set(item, nameof(AccountDeletionRequest.StartedAt), (DateTimeOffset?)(item.StartedAt ?? now));
        });

    public async Task ReleaseAsync(Guid id, int attempt, DateTimeOffset? retryAt, CancellationToken cancellationToken) =>
        await Owned(id, attempt, item =>
        {
            Set(item, nameof(AccountDeletionRequest.LockedUntil), null);
            Set(item, nameof(AccountDeletionRequest.NextAttemptAt), retryAt);
        });

    public Task<IAsyncDisposable?> TryLockAdminDeletionAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_adminLocked)
            {
                return Task.FromResult<IAsyncDisposable?>(null);
            }

            _adminLocked = true;
            return Task.FromResult<IAsyncDisposable?>(new Releaser(this));
        }
    }

    /// <summary>Отменить запрос человека как это сделала бы отмена из кабинета, не глядя на аренду (тесту нужна отмена «посреди» обработки).</summary>
    public void ForceCancel(Guid userId, DateTimeOffset now)
    {
        lock (_lock)
        {
            AccountDeletionRequest item = _items.Single(candidate => candidate.UserId == userId && candidate.Status == AccountDeletionStatus.Pending);
            Set(item, nameof(AccountDeletionRequest.Status), AccountDeletionStatus.Cancelled);
            Set(item, nameof(AccountDeletionRequest.FinishedAt), (DateTimeOffset?)now);
        }
    }

    // Только владелец (номер взятия совпадает) и только ожидающий запрос — как условие WHERE в базе.
    private Task<bool> Owned(Guid id, int attempt, Action<AccountDeletionRequest> change)
    {
        lock (_lock)
        {
            AccountDeletionRequest? item = _items.FirstOrDefault(candidate => candidate.Id == id && candidate.Status == AccountDeletionStatus.Pending && candidate.Attempts == attempt);
            if (item is null)
            {
                return Task.FromResult(false);
            }

            change(item);
            return Task.FromResult(true);
        }
    }

    private sealed class Releaser(InMemoryAccountDeletions owner) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            lock (owner._lock)
            {
                owner._adminLocked = false;
            }

            return ValueTask.CompletedTask;
        }
    }

    private Task<bool> Transition(Guid id, Action<AccountDeletionRequest> change)
    {
        lock (_lock)
        {
            AccountDeletionRequest? item = _items.FirstOrDefault(candidate => candidate.Id == id && candidate.Status == AccountDeletionStatus.Pending);
            if (item is null)
            {
                return Task.FromResult(false);
            }

            change(item);
            return Task.FromResult(true);
        }
    }

    private static void Set(AccountDeletionRequest item, string property, object? value) =>
        typeof(AccountDeletionRequest).GetProperty(property, BindingFlags.Instance | BindingFlags.Public)!.GetSetMethod(nonPublic: true)!.Invoke(item, [value]);
}
