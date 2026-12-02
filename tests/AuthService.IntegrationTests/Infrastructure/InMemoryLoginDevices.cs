using System.Collections.Concurrent;
using AuthService.Core.Abstractions;
using AuthService.Domain.Sessions;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>Устройства сессий в памяти вместо Postgres; Broken — база «упала».</summary>
public sealed class InMemoryLoginDevices : ILoginDeviceStore
{
    private readonly ConcurrentDictionary<string, LoginDevice> _devices = new(StringComparer.Ordinal);

    public bool Broken { get; set; }

    public IReadOnlyCollection<LoginDevice> Devices => [.. _devices.Values];

    public void Reset()
    {
        _devices.Clear();
        Broken = false;
    }

    public void Add(TestUser user, string sessionId, string userAgent)
    {
        ArgumentNullException.ThrowIfNull(user);
        _devices[sessionId] = LoginDevice.Record(sessionId, user.Id, userAgent, DateTimeOffset.UtcNow);
    }

    public void Add(TestUser user, string sessionId, string userAgent, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(user);
        _devices[sessionId] = LoginDevice.Record(sessionId, user.Id, userAgent, createdAt);
    }

    public Task<int> PurgeAsync(DateTimeOffset before, int batchSize, CancellationToken cancellationToken)
    {
        ThrowIfBroken();
        int removed = 0;
        foreach (LoginDevice device in _devices.Values.Where(found => found.CreatedAt < before).OrderBy(found => found.CreatedAt).Take(batchSize))
        {
            if (_devices.TryRemove(device.SessionId, out _))
            {
                removed++;
            }
        }

        return Task.FromResult(removed);
    }

    public Task<bool> RecordAsync(LoginDevice device, CancellationToken cancellationToken)
    {
        ThrowIfBroken();
        return Task.FromResult(_devices.TryAdd(device.SessionId, device));
    }

    public Task<IReadOnlyDictionary<string, string?>> GetUserAgentsAsync(
        Guid userId,
        IReadOnlyCollection<string> sessionIds,
        CancellationToken cancellationToken)
    {
        ThrowIfBroken();
        return Task.FromResult<IReadOnlyDictionary<string, string?>>(_devices.Values
            .Where(device => device.UserId == userId && sessionIds.Contains(device.SessionId))
            .ToDictionary(device => device.SessionId, device => device.UserAgent, StringComparer.Ordinal));
    }

    public Task<IReadOnlyList<string?>> GetKnownUserAgentsAsync(
        Guid userId,
        DateTimeOffset since,
        string exceptSessionId,
        CancellationToken cancellationToken)
    {
        ThrowIfBroken();
        return Task.FromResult<IReadOnlyList<string?>>([
            .. _devices.Values
                .Where(device => device.UserId == userId && device.CreatedAt >= since && device.SessionId != exceptSessionId)
                .Select(device => device.UserAgent)
                .Distinct(),
        ]);
    }

    public Task<int> CountNoticesAsync(Guid userId, DateTimeOffset since, CancellationToken cancellationToken)
    {
        ThrowIfBroken();
        return Task.FromResult(_devices.Values.Count(device => device.UserId == userId && device.NoticeSentAt >= since));
    }

    public Task MarkNoticeSentAsync(string sessionId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ThrowIfBroken();
        if (_devices.TryGetValue(sessionId, out LoginDevice? device))
        {
            device.MarkNoticeSent(at);
        }

        return Task.CompletedTask;
    }

    public Task<int> DeleteForUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        ThrowIfBroken();
        int removed = 0;
        foreach (LoginDevice device in _devices.Values.Where(found => found.UserId == userId))
        {
            if (_devices.TryRemove(device.SessionId, out _))
            {
                removed++;
            }
        }

        return Task.FromResult(removed);
    }

    private void ThrowIfBroken()
    {
        if (Broken)
        {
            throw new InvalidOperationException("База недоступна.");
        }
    }
}
