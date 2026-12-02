using AuthService.Core.Abstractions;
using AuthService.Domain.Sessions;
using Microsoft.EntityFrameworkCore;

namespace AuthService.Infrastructure.Postgres.Sessions;

/// <summary>Устройства сессий в таблице auth.login_devices.</summary>
internal sealed class EfLoginDeviceStore(AuthDbContext db) : ILoginDeviceStore
{
    public async Task<bool> RecordAsync(LoginDevice device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);

        // Вход в другое приложение в той же сессии — та же запись: устройство то же, время — первого входа.
        if (!await db.LoginDevices.AnyAsync(found => found.SessionId == device.SessionId, cancellationToken))
        {
            db.LoginDevices.Add(device);
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }

        return false;
    }

    public async Task<IReadOnlyDictionary<string, string?>> GetUserAgentsAsync(
        Guid userId,
        IReadOnlyCollection<string> sessionIds,
        CancellationToken cancellationToken) =>
        await db.LoginDevices
            .AsNoTracking()
            .Where(found => found.UserId == userId && sessionIds.Contains(found.SessionId))
            .ToDictionaryAsync(found => found.SessionId, found => found.UserAgent, StringComparer.Ordinal, cancellationToken);

    public async Task<IReadOnlyList<string?>> GetKnownUserAgentsAsync(
        Guid userId,
        DateTimeOffset since,
        string exceptSessionId,
        CancellationToken cancellationToken) =>
        await db.LoginDevices
            .AsNoTracking()
            .Where(found => found.UserId == userId && found.CreatedAt >= since && found.SessionId != exceptSessionId)
            .Select(found => found.UserAgent)
            .Distinct()
            .ToListAsync(cancellationToken);

    public async Task<int> CountNoticesAsync(Guid userId, DateTimeOffset since, CancellationToken cancellationToken) =>
        await db.LoginDevices.CountAsync(found => found.UserId == userId && found.NoticeSentAt != null && found.NoticeSentAt >= since, cancellationToken);

    public async Task MarkNoticeSentAsync(string sessionId, DateTimeOffset at, CancellationToken cancellationToken) =>
        await db.LoginDevices.Where(found => found.SessionId == sessionId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(found => found.NoticeSentAt, at), cancellationToken);

    public async Task<int> DeleteForUserAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.LoginDevices.Where(found => found.UserId == userId).ExecuteDeleteAsync(cancellationToken);

    public async Task<int> PurgeAsync(DateTimeOffset before, int batchSize, CancellationToken cancellationToken)
    {
        List<string> ids = await db.LoginDevices
            .Where(found => found.CreatedAt < before)
            .OrderBy(found => found.CreatedAt)
            .Select(found => found.SessionId)
            .Take(batchSize)
            .ToListAsync(cancellationToken);
        return ids.Count == 0 ? 0 : await db.LoginDevices.Where(found => ids.Contains(found.SessionId)).ExecuteDeleteAsync(cancellationToken);
    }
}
