using System.Security.Cryptography;
using System.Text;
using AuthService.Core.Abstractions;
using AuthService.Domain.FirstSetup;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>Первичная настройка в памяти вместо Postgres: те же правила, что у <c>EfFirstSetupStore</c> (попытка расходуется до сравнения, закрытие, срок, лимит).</summary>
public sealed class InMemoryFirstSetupStore : IFirstSetupStore
{
    private readonly Lock _lock = new();
    private string? _hash;
    private DateTimeOffset _expiresAt;
    private int _attempts;
    private DateTimeOffset? _closedAt;

    /// <summary>Сколько проверок израсходовано с последнего выпуска.</summary>
    public int Attempts
    {
        get
        {
            lock (_lock)
            {
                return _attempts;
            }
        }
    }

    public bool HasCode
    {
        get
        {
            lock (_lock)
            {
                return _hash is not null;
            }
        }
    }

    public bool IsClosed
    {
        get
        {
            lock (_lock)
            {
                return _closedAt is not null;
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _hash = null;
            _attempts = 0;
            _closedAt = null;
            ThrowOnRead = false;
        }
    }

    public Task IssueAsync(string codeHash, DateTimeOffset now, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _hash = codeHash;
            _expiresAt = now + lifetime;
            _attempts = 0;
            _closedAt = null;
        }

        return Task.CompletedTask;
    }

    public Task<FirstSetupAttempt> TryAttemptAsync(string codeHash, DateTimeOffset now, int maxAttempts, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_hash is null || _closedAt is not null)
            {
                return Task.FromResult(FirstSetupAttempt.Closed);
            }

            if (_expiresAt <= now)
            {
                return Task.FromResult(FirstSetupAttempt.Expired);
            }

            if (_attempts >= maxAttempts)
            {
                return Task.FromResult(FirstSetupAttempt.Locked);
            }

            _attempts++;
            bool same = CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(_hash), Encoding.ASCII.GetBytes(codeHash));
            return Task.FromResult(same ? FirstSetupAttempt.Accepted : FirstSetupAttempt.Wrong);
        }
    }

    public Task CloseAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_hash is not null)
            {
                _closedAt ??= now;
            }
        }

        return Task.CompletedTask;
    }

    public Task<bool> TryClaimAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_hash is null || _closedAt is not null || _expiresAt <= now)
            {
                return Task.FromResult(false);
            }

            _closedAt = now;
            return Task.FromResult(true);
        }
    }

    public Task ReleaseAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _closedAt = null;
        }

        return Task.CompletedTask;
    }

    /// <summary>Чтение состояния падает, как при недоступной базе.</summary>
    public bool ThrowOnRead { get; set; }

    public Task<bool> IsOpenAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (ThrowOnRead)
        {
            throw new InvalidOperationException("База недоступна.");
        }

        lock (_lock)
        {
            return Task.FromResult(_hash is not null && _closedAt is null && _expiresAt > now);
        }
    }
}
