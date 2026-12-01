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

            if (pending.LockedUntil > now)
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
                    .Where(item => item.Status == AccountDeletionStatus.Pending && item.ScheduledAt <= now && (item.LockedUntil is null || item.LockedUntil <= now))
                    .OrderBy(item => item.ScheduledAt)
                    .Take(batchSize),
            ];
            foreach (AccountDeletionRequest item in due)
            {
                Set(item, nameof(AccountDeletionRequest.LockedUntil), (DateTimeOffset?)(now + lease));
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

    public Task ReleaseAsync(Guid id, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            AccountDeletionRequest? item = _items.FirstOrDefault(candidate => candidate.Id == id && candidate.Status == AccountDeletionStatus.Pending);
            if (item is not null)
            {
                Set(item, nameof(AccountDeletionRequest.LockedUntil), null);
            }
        }

        return Task.CompletedTask;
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
