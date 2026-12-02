using AuthService.Core.Abstractions;
using AuthService.Domain.Invitations;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AuthService.Infrastructure.Postgres.Invitations;

/// <summary>Приглашения в таблице auth.invitations; переходы состояния — одним UPDATE с условием на прежнее состояние.</summary>
internal sealed class EfInvitationStore(AuthDbContext db) : IInvitationStore
{
    private const string UNIQUE_VIOLATION = PostgresErrorCodes.UniqueViolation;

    public async Task<bool> AddAsync(Invitation invitation, CancellationToken cancellationToken)
    {
        db.Invitations.Add(invitation);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: UNIQUE_VIOLATION })
        {
            db.Entry(invitation).State = EntityState.Detached;
            return false;
        }
    }

    public Task<Invitation?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Invitations.AsNoTracking().FirstOrDefaultAsync(invitation => invitation.Id == id, cancellationToken);

    public Task<Invitation?> FindByTokenHashAsync(string tokenHash, CancellationToken cancellationToken) =>
        db.Invitations.AsNoTracking().FirstOrDefaultAsync(invitation => invitation.TokenHash == tokenHash, cancellationToken);

    public Task<Invitation?> FindPendingAsync(string clientId, InvitationChannel channel, string address, CancellationToken cancellationToken) =>
        db.Invitations.AsNoTracking().FirstOrDefaultAsync(
            invitation => invitation.ClientId == clientId
                && invitation.Channel == channel
                && invitation.Address == address
                && invitation.Status == InvitationStatus.Pending,
            cancellationToken);

    public async Task<IReadOnlyList<Invitation>> ListAsync(string clientId, int limit, CancellationToken cancellationToken) =>
        await db.Invitations.AsNoTracking()
            .Where(invitation => invitation.ClientId == clientId)
            .OrderByDescending(invitation => invitation.CreatedAt)
            .ThenByDescending(invitation => invitation.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);

    public async Task<bool> TryAcceptAsync(Guid id, Guid userId, DateTimeOffset now, CancellationToken cancellationToken) =>
        await db.Invitations
            .Where(invitation => invitation.Id == id && invitation.Status == InvitationStatus.Pending && invitation.ExpiresAt > now)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(invitation => invitation.Status, InvitationStatus.Accepted)
                    .SetProperty(invitation => invitation.AcceptedAt, now)
                    .SetProperty(invitation => invitation.AcceptedBy, userId),
                cancellationToken) == 1;

    public async Task<bool> TryReopenAsync(Guid id, Guid userId, CancellationToken cancellationToken)
    {
        try
        {
            return await db.Invitations
                .Where(invitation => invitation.Id == id && invitation.Status == InvitationStatus.Accepted && invitation.AcceptedBy == userId)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(invitation => invitation.Status, InvitationStatus.Pending)
                        .SetProperty(invitation => invitation.AcceptedAt, (DateTimeOffset?)null)
                        .SetProperty(invitation => invitation.AcceptedBy, (Guid?)null),
                    cancellationToken) == 1;
        }
        catch (DbUpdateException)
        {
            // Пока шла выдача, на тот же адрес создали новое приглашение — уникальный индекс не даёт второго «ожидающего»: это приглашение остаётся принятым.
            return false;
        }
    }

    public async Task<bool> TryRevokeAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken) =>
        await db.Invitations
            .Where(invitation => invitation.Id == id && invitation.Status == InvitationStatus.Pending)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(invitation => invitation.Status, InvitationStatus.Revoked)
                    .SetProperty(invitation => invitation.RevokedAt, now),
                cancellationToken) == 1;

    public async Task<bool> TryExpireAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken) =>
        await db.Invitations
            .Where(invitation => invitation.Id == id && invitation.Status == InvitationStatus.Pending && invitation.ExpiresAt <= now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(invitation => invitation.Status, InvitationStatus.Expired), cancellationToken) == 1;

    public async Task<bool> TryRenewAsync(Guid id, string tokenHash, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        try
        {
            return await db.Invitations
                .Where(invitation => invitation.Id == id
                    && (invitation.Status == InvitationStatus.Pending || invitation.Status == InvitationStatus.Expired))
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(invitation => invitation.Status, InvitationStatus.Pending)
                        .SetProperty(invitation => invitation.TokenHash, tokenHash)
                        .SetProperty(invitation => invitation.ExpiresAt, expiresAt),
                    cancellationToken) == 1;
        }
        catch (Exception exception) when (IsUniqueViolation(exception))
        {
            return false; // на этот адрес уже есть другое ожидающее приглашение
        }
    }

    public async Task<IReadOnlyList<Guid>> EraseForPersonAsync(Guid userId, IReadOnlyCollection<string> addresses, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(addresses);

        string[] wanted = [.. addresses];
        Guid[] ids = await db.Invitations.AsNoTracking()
            .Where(invitation => wanted.Contains(invitation.Address) || invitation.AcceptedBy == userId)
            .Select(invitation => invitation.Id)
            .ToArrayAsync(cancellationToken);
        if (ids.Length > 0)
        {
            await db.Invitations.Where(invitation => ids.Contains(invitation.Id)).ExecuteDeleteAsync(cancellationToken);
        }

        // Приглашения, которые создал он, остаются (они нужны приложению), но без его имени.
        await db.Invitations
            .Where(invitation => invitation.InvitedBy == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(invitation => invitation.InvitedByName, (string?)null), cancellationToken);
        return ids;
    }

    private static bool IsUniqueViolation(Exception exception) =>
        exception is PostgresException { SqlState: UNIQUE_VIOLATION }
        || exception is DbUpdateException { InnerException: PostgresException { SqlState: UNIQUE_VIOLATION } };
    public async Task<int> PurgeFinishedAsync(DateTimeOffset before, int batchSize, CancellationToken cancellationToken)
    {
        // Конечный статус и момент перехода в него: принято — AcceptedAt, отозвано — RevokedAt, просрочено — срок ссылки (статус Expired пишется, когда
        // ссылку открыли после срока; ожидающая и не открытая после срока — тоже просрочена). Ожидающие с неистёкшим сроком сюда не попадают.
        List<Guid> ids = await db.Invitations
            .Where(invitation =>
                (invitation.Status == InvitationStatus.Accepted && (invitation.AcceptedAt ?? invitation.CreatedAt) < before)
                || (invitation.Status == InvitationStatus.Revoked && (invitation.RevokedAt ?? invitation.CreatedAt) < before)
                || ((invitation.Status == InvitationStatus.Pending || invitation.Status == InvitationStatus.Expired) && invitation.ExpiresAt < before))
            .OrderBy(invitation => invitation.CreatedAt)
            .Select(invitation => invitation.Id)
            .Take(batchSize)
            .ToListAsync(cancellationToken);
        return ids.Count == 0 ? 0 : await db.Invitations.Where(invitation => ids.Contains(invitation.Id)).ExecuteDeleteAsync(cancellationToken);
    }
}
