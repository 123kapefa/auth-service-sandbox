using System.Security.Cryptography;
using System.Text;
using AuthService.Core.Abstractions;
using AuthService.Domain.FirstSetup;
using Microsoft.EntityFrameworkCore;

namespace AuthService.Infrastructure.Postgres.FirstSetup;

/// <summary>Первичная настройка в таблице auth.first_setup (одна строка); переходы — одним UPDATE с условием.</summary>
internal sealed class EfFirstSetupStore(AuthDbContext db) : IFirstSetupStore
{
    public async Task IssueAsync(string codeHash, DateTimeOffset now, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        FirstSetupState fresh = FirstSetupState.Issue(codeHash, now, lifetime);

        // Замена строки целиком: удалить прежнюю и добавить новую одной транзакцией; два экземпляра, стартующие одновременно, выпустят по коду,
        // действовать будет последний (в журнале оставшегося экземпляра код может не подойти — перезапустите один).
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.FirstSetup.ExecuteDeleteAsync(cancellationToken);
        db.FirstSetup.Add(fresh);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        db.Entry(fresh).State = EntityState.Detached;
    }

    public async Task<FirstSetupAttempt> TryAttemptAsync(string codeHash, DateTimeOffset now, int maxAttempts, CancellationToken cancellationToken)
    {
        // Попытка расходуется до сравнения и одним обновлением с условиями: параллельные запросы не пройдут лимит, а закрытая, просроченная
        // или исчерпавшая лимит строка не принимает даже верный код.
        int taken = await db.FirstSetup
            .Where(state => state.Id == FirstSetupState.ROW_ID && state.ClosedAt == null && state.ExpiresAt > now && state.Attempts < maxAttempts)
            .ExecuteUpdateAsync(setters => setters.SetProperty(state => state.Attempts, state => state.Attempts + 1), cancellationToken);

        if (taken == 0)
        {
            FirstSetupState? state = await db.FirstSetup.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
            return state switch
            {
                null => FirstSetupAttempt.Closed,
                { ClosedAt: not null } => FirstSetupAttempt.Closed,
                { ExpiresAt: var expires } when expires <= now => FirstSetupAttempt.Expired,
                _ => FirstSetupAttempt.Locked,
            };
        }

        string? stored = await db.FirstSetup.AsNoTracking().Select(state => state.CodeHash).FirstOrDefaultAsync(cancellationToken);
        if (stored is null)
        {
            return FirstSetupAttempt.Closed;
        }

        // Сравнение хешей за постоянное время.
        bool same = CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(stored), Encoding.ASCII.GetBytes(codeHash));
        return same ? FirstSetupAttempt.Accepted : FirstSetupAttempt.Wrong;
    }

    public async Task CloseAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        await db.FirstSetup
            .Where(state => state.ClosedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(state => state.ClosedAt, now), cancellationToken);

    public async Task<bool> TryClaimAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        await db.FirstSetup
            .Where(state => state.ClosedAt == null && state.ExpiresAt > now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(state => state.ClosedAt, now), cancellationToken) == 1;

    public async Task ReleaseAsync(CancellationToken cancellationToken) =>
        await db.FirstSetup
            .ExecuteUpdateAsync(setters => setters.SetProperty(state => state.ClosedAt, (DateTimeOffset?)null), cancellationToken);

    public Task<bool> IsOpenAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        db.FirstSetup.AsNoTracking().AnyAsync(state => state.ClosedAt == null && state.ExpiresAt > now, cancellationToken);
}
