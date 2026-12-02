using System.Reflection;
using AuthService.Core.Abstractions;
using AuthService.Domain.Invitations;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>
/// Приглашения в памяти вместо Postgres. Каждый переход состояния — под одной блокировкой, как один UPDATE с условием в базе: гонка двух принятий
/// даёт победителя ровно одному. Поля сущности закрыты (private set) — как и в базе, состояние меняют только эти переходы.
/// </summary>
public sealed class InMemoryInvitationStore : IInvitationStore
{
    private readonly Lock _lock = new();
    private readonly List<Invitation> _items = [];

    public IReadOnlyList<Invitation> Items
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

    /// <summary>Сдвинуть срок (тесту нужно «время вышло» без ожидания).</summary>
    public void SetExpiresAt(Guid id, DateTimeOffset expiresAt)
    {
        lock (_lock)
        {
            Set(_items.Single(item => item.Id == id), nameof(Invitation.ExpiresAt), expiresAt);
        }
    }

    /// <summary>Состарить приглашение: все его даты (создание, срок, принятие, отзыв) сдвигаются в прошлое — тесту нужен «статус был давно» без ожидания.</summary>
    public void Age(Guid id, TimeSpan by)
    {
        lock (_lock)
        {
            Invitation item = _items.Single(candidate => candidate.Id == id);
            Set(item, nameof(Invitation.CreatedAt), item.CreatedAt - by);
            Set(item, nameof(Invitation.ExpiresAt), item.ExpiresAt - by);
            Set(item, nameof(Invitation.AcceptedAt), item.AcceptedAt - by);
            Set(item, nameof(Invitation.RevokedAt), item.RevokedAt - by);
        }
    }

    public Task<int> PurgeFinishedAsync(DateTimeOffset before, int batchSize, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Invitation[] expired =
            [
                .. _items
                    .Where(item =>
                        (item.Status == InvitationStatus.Accepted && (item.AcceptedAt ?? item.CreatedAt) < before)
                        || (item.Status == InvitationStatus.Revoked && (item.RevokedAt ?? item.CreatedAt) < before)
                        || ((item.Status == InvitationStatus.Pending || item.Status == InvitationStatus.Expired) && item.ExpiresAt < before))
                    .OrderBy(item => item.CreatedAt)
                    .Take(batchSize),
            ];
            foreach (Invitation item in expired)
            {
                _items.Remove(item);
            }

            return Task.FromResult(expired.Length);
        }
    }

    public Task<bool> AddAsync(Invitation invitation, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_items.Any(item => item.Status == InvitationStatus.Pending && invitation.Status == InvitationStatus.Pending
                && item.ClientId == invitation.ClientId && item.Channel == invitation.Channel && item.Address == invitation.Address))
            {
                return Task.FromResult(false);
            }

            _items.Add(invitation);
            return Task.FromResult(true);
        }
    }

    public Task<Invitation?> FindAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Find(item => item.Id == id));

    public Task<Invitation?> FindByTokenHashAsync(string tokenHash, CancellationToken cancellationToken) =>
        Task.FromResult(Find(item => item.TokenHash == tokenHash));

    public Task<Invitation?> FindPendingAsync(string clientId, InvitationChannel channel, string address, CancellationToken cancellationToken) =>
        Task.FromResult(Find(item => item.ClientId == clientId && item.Channel == channel && item.Address == address && item.Status == InvitationStatus.Pending));

    public Task<IReadOnlyList<Invitation>> ListAsync(string clientId, int limit, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<Invitation>>([.. _items.Where(item => item.ClientId == clientId).OrderByDescending(item => item.CreatedAt).Take(limit)]);
        }
    }

    public Task<bool> TryAcceptAsync(Guid id, Guid userId, DateTimeOffset now, CancellationToken cancellationToken) =>
        Transition(id, item => item.Status == InvitationStatus.Pending && item.ExpiresAt > now, item =>
        {
            Set(item, nameof(Invitation.Status), InvitationStatus.Accepted);
            Set(item, nameof(Invitation.AcceptedAt), (DateTimeOffset?)now);
            Set(item, nameof(Invitation.AcceptedBy), (Guid?)userId);
        });

    public Task<bool> TryReopenAsync(Guid id, Guid userId, CancellationToken cancellationToken) =>
        Transition(id, item => item.Status == InvitationStatus.Accepted && item.AcceptedBy == userId, item =>
        {
            Set(item, nameof(Invitation.Status), InvitationStatus.Pending);
            Set(item, nameof(Invitation.AcceptedAt), (DateTimeOffset?)null);
            Set(item, nameof(Invitation.AcceptedBy), (Guid?)null);
        });

    public Task<bool> TryRevokeAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken) =>
        Transition(id, item => item.Status == InvitationStatus.Pending, item =>
        {
            Set(item, nameof(Invitation.Status), InvitationStatus.Revoked);
            Set(item, nameof(Invitation.RevokedAt), (DateTimeOffset?)now);
        });

    public Task<bool> TryExpireAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken) =>
        Transition(id, item => item.Status == InvitationStatus.Pending && item.ExpiresAt <= now, item => Set(item, nameof(Invitation.Status), InvitationStatus.Expired));

    public Task<bool> TryRenewAsync(Guid id, string tokenHash, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Invitation? item = _items.FirstOrDefault(candidate => candidate.Id == id);
            if (item is null || item.Status is not (InvitationStatus.Pending or InvitationStatus.Expired))
            {
                return Task.FromResult(false);
            }

            bool taken = _items.Any(other => other.Id != id && other.Status == InvitationStatus.Pending
                && other.ClientId == item.ClientId && other.Channel == item.Channel && other.Address == item.Address);
            if (taken)
            {
                return Task.FromResult(false);
            }

            Set(item, nameof(Invitation.Status), InvitationStatus.Pending);
            Set(item, nameof(Invitation.TokenHash), tokenHash);
            Set(item, nameof(Invitation.ExpiresAt), expiresAt);
            return Task.FromResult(true);
        }
    }

    public Task<IReadOnlyList<Guid>> EraseForPersonAsync(Guid userId, IReadOnlyCollection<string> addresses, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Guid[] ids = [.. _items.Where(item => addresses.Contains(item.Address) || item.AcceptedBy == userId).Select(item => item.Id)];
            _items.RemoveAll(item => ids.Contains(item.Id));
            foreach (Invitation item in _items.Where(item => item.InvitedBy == userId))
            {
                Set(item, nameof(Invitation.InvitedByName), null);
            }

            return Task.FromResult<IReadOnlyList<Guid>>(ids);
        }
    }

    private Invitation? Find(Func<Invitation, bool> predicate)
    {
        lock (_lock)
        {
            return _items.FirstOrDefault(predicate);
        }
    }

    private Task<bool> Transition(Guid id, Func<Invitation, bool> condition, Action<Invitation> change)
    {
        lock (_lock)
        {
            Invitation? item = _items.FirstOrDefault(candidate => candidate.Id == id);
            if (item is null || !condition(item))
            {
                return Task.FromResult(false);
            }

            change(item);
            return Task.FromResult(true);
        }
    }

    private static void Set(Invitation item, string property, object? value) =>
        typeof(Invitation).GetProperty(property, BindingFlags.Instance | BindingFlags.Public)!.GetSetMethod(nonPublic: true)!.Invoke(item, [value]);
}
