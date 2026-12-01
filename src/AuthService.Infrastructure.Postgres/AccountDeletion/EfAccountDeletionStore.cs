using System.Data;
using System.Data.Common;
using AuthService.Core.Abstractions;
using AuthService.Domain.AccountDeletion;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace AuthService.Infrastructure.Postgres.AccountDeletion;

/// <summary>
/// Запросы на удаление аккаунта в таблице auth.account_deletion_requests. Переходы состояния — одним UPDATE с условием на прежнее состояние;
/// взятие в работу — одним запросом <c>FOR UPDATE SKIP LOCKED</c> с арендой (как у очереди доставки): несколько экземпляров сервиса не берут один запрос дважды.
/// </summary>
internal sealed class EfAccountDeletionStore(AuthDbContext db) : IAccountDeletionStore
{
    private const string CLAIM = """
        WITH due AS (
          SELECT r.id FROM auth.account_deletion_requests r
          WHERE r.status = 'Pending' AND r.scheduled_at <= @now AND (r.locked_until IS NULL OR r.locked_until <= @now)
          ORDER BY r.scheduled_at
          LIMIT @batch
          FOR UPDATE OF r SKIP LOCKED)
        UPDATE auth.account_deletion_requests r
        SET locked_until = @until
        FROM due WHERE r.id = due.id
        RETURNING r.id
        """;

    public Task<AccountDeletionRequest?> FindPendingAsync(Guid userId, CancellationToken cancellationToken) =>
        db.AccountDeletionRequests.AsNoTracking()
            .FirstOrDefaultAsync(request => request.UserId == userId && request.Status == AccountDeletionStatus.Pending, cancellationToken);

    public Task<AccountDeletionRequest?> FindLatestAsync(Guid userId, CancellationToken cancellationToken) =>
        db.AccountDeletionRequests.AsNoTracking()
            .Where(request => request.UserId == userId)
            .OrderByDescending(request => request.RequestedAt)
            .ThenByDescending(request => request.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<bool> AddAsync(AccountDeletionRequest request, CancellationToken cancellationToken)
    {
        db.AccountDeletionRequests.Add(request);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.Entry(request).State = EntityState.Detached;
            return false;
        }
    }

    public async Task<AccountDeletionCancelResult> TryCancelAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        int cancelled = await db.AccountDeletionRequests
            .Where(request => request.UserId == userId
                && request.Status == AccountDeletionStatus.Pending
                && (request.LockedUntil == null || request.LockedUntil <= now))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(request => request.Status, AccountDeletionStatus.Cancelled)
                    .SetProperty(request => request.FinishedAt, now),
                cancellationToken);
        if (cancelled == 1)
        {
            return AccountDeletionCancelResult.Cancelled;
        }

        // Не отменили: либо ожидающего нет, либо его уже удаляет фоновый обработчик.
        return await db.AccountDeletionRequests.AnyAsync(
            request => request.UserId == userId && request.Status == AccountDeletionStatus.Pending, cancellationToken)
            ? AccountDeletionCancelResult.InProgress
            : AccountDeletionCancelResult.NotPending;
    }

    public async Task<IReadOnlyList<AccountDeletionRequest>> ClaimDueAsync(
        int batchSize, TimeSpan lease, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Выбор и пометка — одним запросом: FOR UPDATE SKIP LOCKED не даёт двум экземплярам взять одну строку. Обычный запрос ADO, а не FromSql:
        // EF оборачивает такой запрос в подзапрос, а UPDATE ... RETURNING внутри подзапроса Postgres не принимает.
        DbConnection connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        List<Guid> ids = [];
        await using (DbCommand command = connection.CreateCommand())
        {
            command.CommandText = CLAIM;
            command.Parameters.Add(new NpgsqlParameter("now", now) { NpgsqlDbType = NpgsqlDbType.TimestampTz });
            command.Parameters.Add(new NpgsqlParameter("batch", batchSize) { NpgsqlDbType = NpgsqlDbType.Integer });
            command.Parameters.Add(new NpgsqlParameter("until", now + lease) { NpgsqlDbType = NpgsqlDbType.TimestampTz });
            await using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                ids.Add(reader.GetGuid(0));
            }
        }

        if (ids.Count == 0)
        {
            return [];
        }

        return await db.AccountDeletionRequests.AsNoTracking()
            .Where(request => ids.Contains(request.Id))
            .OrderBy(request => request.ScheduledAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> TryCompleteAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken) =>
        await db.AccountDeletionRequests
            .Where(request => request.Id == id && request.Status == AccountDeletionStatus.Pending)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(request => request.Status, AccountDeletionStatus.Completed)
                    .SetProperty(request => request.FinishedAt, now)
                    .SetProperty(request => request.LockedUntil, (DateTimeOffset?)null),
                cancellationToken) == 1;

    public async Task<bool> TryBlockAsync(Guid id, IReadOnlyList<string> apps, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(apps);
        string[] blocked = [.. apps];
        return await db.AccountDeletionRequests
            .Where(request => request.Id == id && request.Status == AccountDeletionStatus.Pending)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(request => request.Status, AccountDeletionStatus.Blocked)
                    .SetProperty(request => request.FinishedAt, now)
                    .SetProperty(request => request.BlockedApps, blocked)
                    .SetProperty(request => request.LockedUntil, (DateTimeOffset?)null),
                cancellationToken) == 1;
    }

    public async Task ReleaseAsync(Guid id, CancellationToken cancellationToken) =>
        await db.AccountDeletionRequests
            .Where(request => request.Id == id && request.Status == AccountDeletionStatus.Pending)
            .ExecuteUpdateAsync(setters => setters.SetProperty(request => request.LockedUntil, (DateTimeOffset?)null), cancellationToken);
}
