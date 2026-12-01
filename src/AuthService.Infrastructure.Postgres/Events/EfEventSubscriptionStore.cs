using AuthService.Core.Abstractions;
using AuthService.Domain.Events;
using Microsoft.EntityFrameworkCore;

namespace AuthService.Infrastructure.Postgres.Events;

/// <summary>Подписки на события в таблице auth.event_subscriptions.</summary>
internal sealed class EfEventSubscriptionStore(AuthDbContext db) : IEventSubscriptionStore
{
    public async Task<IReadOnlyList<EventSubscription>> ListAsync(CancellationToken cancellationToken) =>
        await db.EventSubscriptions.AsNoTracking().OrderBy(subscription => subscription.CreatedAt).ThenBy(subscription => subscription.Id).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<EventSubscription>> ListEnabledAsync(CancellationToken cancellationToken) =>
        await db.EventSubscriptions.AsNoTracking().Where(subscription => subscription.Enabled).ToListAsync(cancellationToken);

    public Task<EventSubscription?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.EventSubscriptions.FirstOrDefaultAsync(subscription => subscription.Id == id, cancellationToken);

    public async Task AddAsync(EventSubscription subscription, CancellationToken cancellationToken)
    {
        db.EventSubscriptions.Add(subscription);
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task SaveAsync(EventSubscription subscription, CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);

    public async Task RemoveAsync(EventSubscription subscription, CancellationToken cancellationToken)
    {
        db.EventSubscriptions.Remove(subscription);
        await db.SaveChangesAsync(cancellationToken);
    }

    // Одним запросом, не через сущность: доставка идёт параллельно с правкой подписки в админке, и перезаписывать из-за этого её настройки нельзя.
    public async Task RecordDeliveryAsync(Guid id, string? error, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (error is null)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE auth.event_subscriptions SET last_success_at = {now}, last_error = NULL WHERE id = {id}", cancellationToken);
            return;
        }

        string trimmed = error.Length <= EventSubscription.MAX_ERROR_LENGTH ? error : error[..EventSubscription.MAX_ERROR_LENGTH];
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE auth.event_subscriptions SET last_failure_at = {now}, last_error = {trimmed} WHERE id = {id}", cancellationToken);
    }
}
