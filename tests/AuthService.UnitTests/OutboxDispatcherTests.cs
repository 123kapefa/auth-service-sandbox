using AuthService.Core.Abstractions;
using AuthService.Core.Features.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AuthService.UnitTests;

/// <summary>14.1: диспетчер очереди без базы — когда получателей нет, когда ломается хранилище, как растёт пауза, как сообщается состояние.</summary>
public sealed class OutboxDispatcherTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task NoHandlers_NothingIsClaimed_ButStateIsReported()
    {
        var store = new FakeStore();
        var observer = new FakeObserver();
        OutboxDispatcher dispatcher = Create(store, [], observer);

        int handled = await dispatcher.DispatchOnceAsync(CancellationToken.None);

        Assert.Equal(0, handled);
        Assert.Equal(0, store.Claims); // событий принимать некому: сообщения лежат в очереди
        Assert.Single(observer.States);
    }

    [Fact]
    public async Task Success_MarksDelivered_Failure_MarksFailedWithPause()
    {
        var store = new FakeStore { Queue = [Message(1, attempt: 1), Message(2, attempt: 1)] };
        var handler = new ScriptedHandler(sequence => sequence == 2 ? new InvalidOperationException("нет связи") : null);
        OutboxDispatcher dispatcher = Create(store, [handler], new FakeObserver());

        int handled = await dispatcher.DispatchOnceAsync(CancellationToken.None);

        Assert.Equal(2, handled);
        Assert.Equal([1L], store.Delivered);
        (long failedId, string error, DateTimeOffset next, bool dead) = Assert.Single(store.Failed);
        Assert.Equal(2, failedId);
        Assert.Equal("InvalidOperationException: нет связи", error);
        Assert.True(next > s_now);
        Assert.False(dead);
    }

    [Fact]
    public async Task RecordedError_DoesNotKeepQueryOfReceiverUrl()
    {
        var store = new FakeStore { Queue = [Message(1, attempt: 1)] };
        var handler = new ScriptedHandler(_ => new HttpRequestException("Connection refused (https://hooks.example.com/orders?token=SECRET-TOKEN&x=1)"));
        OutboxDispatcher dispatcher = Create(store, [handler], new FakeObserver());

        await dispatcher.DispatchOnceAsync(CancellationToken.None);

        string error = Assert.Single(store.Failed).Error;
        Assert.Contains("https://hooks.example.com/orders", error, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-TOKEN", error, StringComparison.Ordinal); // токен в адресе вебхука не оседает в базе
    }

    [Fact]
    public async Task ReceiverTimeout_IsFailureNotShutdown()
    {
        var store = new FakeStore { Queue = [Message(1, attempt: 1)] };
        var handler = new ScriptedHandler(_ => new TaskCanceledException("таймаут"));
        OutboxDispatcher dispatcher = Create(store, [handler], new FakeObserver());

        int handled = await dispatcher.DispatchOnceAsync(CancellationToken.None); // токен сервиса жив: исключение не выходит наружу

        Assert.Equal(1, handled);
        Assert.Single(store.Failed);
    }

    [Fact]
    public async Task LastAttempt_MarksDead()
    {
        var store = new FakeStore { Queue = [Message(1, attempt: 30)] };
        OutboxDispatcher dispatcher = Create(store, [new ScriptedHandler(_ => new InvalidOperationException("всё ещё нет"))], new FakeObserver(), maxAttempts: 30);

        await dispatcher.DispatchOnceAsync(CancellationToken.None);

        Assert.True(Assert.Single(store.Failed).Dead);
    }

    [Fact]
    public async Task Cancellation_IsNotAFailure_MessageStaysClaimedUntilLeaseEnds()
    {
        var store = new FakeStore { Queue = [Message(1, attempt: 1)] };
        var handler = new ScriptedHandler(_ => null);
        OutboxDispatcher dispatcher = Create(store, [handler], new FakeObserver());

        using var shutdown = new CancellationTokenSource();
        handler.OnCall = () => shutdown.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dispatcher.DispatchOnceAsync(shutdown.Token));

        Assert.Empty(store.Failed); // остановка сервиса — не сбой доставки: попытка не сгорает
        Assert.Empty(store.Delivered);
        Assert.Equal([1L], store.Released); // сообщение возвращено в очередь сразу, без ожидания аренды
    }

    [Fact]
    public async Task StoreFailure_DoesNotStopTheLoop()
    {
        var store = new FakeStore { FailClaims = true };
        OutboxDispatcher dispatcher = Create(store, [new ScriptedHandler(_ => null)], new FakeObserver());
        using var cts = new CancellationTokenSource();

        await dispatcher.StartAsync(cts.Token);
        await Task.Delay(50);
        await cts.CancelAsync();
        await dispatcher.StopAsync(CancellationToken.None);

        Assert.True(store.Claims >= 1); // база недоступна: цикл пробует снова, а не падает
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 20)]
    [InlineData(10, 2560)]
    [InlineData(11, 3600)]
    [InlineData(100, 3600)]
    public void Backoff_Doubles_UpToLimit_WithSmallJitter(int attempt, double expectedSeconds)
    {
        OutboxDispatcher dispatcher = Create(new FakeStore(), [new ScriptedHandler(_ => null)], new FakeObserver());

        for (int i = 0; i < 50; i++)
        {
            double seconds = dispatcher.Backoff(attempt).TotalSeconds;
            Assert.InRange(seconds, expectedSeconds * 0.8, expectedSeconds * 1.2 + 0.001);
        }
    }

    private static OutboxDispatcher Create(FakeStore store, IEnumerable<IOutboxHandler> handlers, FakeObserver observer, int maxAttempts = 30)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IOutboxStore>(store);
        return new OutboxDispatcher(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            handlers,
            Options.Create(new OutboxOptions { MaxAttempts = maxAttempts, PollSeconds = 1, InitialBackoffSeconds = 5, MaxBackoffSeconds = 3600 }),
            new FixedTime(s_now),
            observer,
            NullLogger<OutboxDispatcher>.Instance);
    }

    private static OutboxDelivery Message(long sequence, int attempt) =>
        new(Guid.CreateVersion7(), sequence, "user.blocked", "u1", "{}", s_now, attempt);

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeObserver : IOutboxObserver
    {
        public List<OutboxState> States { get; } = [];

        public void Updated(OutboxState state) => States.Add(state);
    }

    private sealed class ScriptedHandler(Func<long, Exception?> fail) : IOutboxHandler
    {
        public Action? OnCall { get; set; }

        public Task DeliverAsync(OutboxDelivery message, CancellationToken cancellationToken)
        {
            OnCall?.Invoke();
            if (fail(message.Sequence) is { } exception)
            {
                return Task.FromException(exception);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStore : IOutboxStore
    {
        public List<OutboxDelivery> Queue { get; set; } = [];

        public int Claims { get; private set; }

        public bool FailClaims { get; set; }

        public List<long> Delivered { get; } = [];

        public List<(long Sequence, string Error, DateTimeOffset Next, bool Dead)> Failed { get; } = [];

        public Task<IReadOnlyList<OutboxDelivery>> ClaimAsync(int batchSize, TimeSpan lease, int maxAttempts, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Claims++;
            if (FailClaims)
            {
                throw new InvalidOperationException("база недоступна");
            }

            IReadOnlyList<OutboxDelivery> batch = [.. Queue];
            foreach (OutboxDelivery message in batch)
            {
                _sequences[message.Id] = message.Sequence;
            }

            Queue = [];
            return Task.FromResult(batch);
        }

        public Task<bool> MarkDeliveredAsync(Guid id, int attempt, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Delivered.Add(IdToSequence(id));
            return Task.FromResult(true);
        }

        public Task<bool> MarkFailedAsync(Guid id, int attempt, string error, DateTimeOffset nextAttemptAt, bool dead, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Failed.Add((IdToSequence(id), error, nextAttemptAt, dead));
            return Task.FromResult(true);
        }

        public Task<bool> RenewLeaseAsync(Guid id, int attempt, TimeSpan lease, DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(true);

        public List<long> Released { get; } = [];

        public Task ReleaseAsync(Guid id, int attempt, CancellationToken cancellationToken)
        {
            Released.Add(IdToSequence(id));
            return Task.CompletedTask;
        }

        public Task<int> AnonymizeUserEventsAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult(0);

        public Task<OutboxState> StateAsync(DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(new OutboxState(0, 0, 0));

        public Task<int> PurgeAsync(DateTimeOffset deliveredBefore, DateTimeOffset deadBefore, CancellationToken cancellationToken) => Task.FromResult(0);

        // Сообщения заводятся с известными номерами: id → номер по порядку выдачи.
        private readonly Dictionary<Guid, long> _sequences = [];

        private long IdToSequence(Guid id) => _sequences.GetValueOrDefault(id);
    }
}
