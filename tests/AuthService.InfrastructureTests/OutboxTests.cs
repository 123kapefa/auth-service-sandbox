using AuthService.Core.Abstractions;
using AuthService.Core.Features.Outbox;
using AuthService.Domain.AuditLog;
using AuthService.Infrastructure.Postgres;
using AuthService.InfrastructureTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace AuthService.InfrastructureTests;

/// <summary>
/// Очередь доставки (outbox, 14.1) на настоящем Postgres: запись вместе с журналом одной транзакцией, порядок по ключу, паузы после сбоя, несколько
/// экземпляров без двойной доставки, перезапуск (аренда), «мёртвые» сообщения, состояние для метрик.
/// </summary>
[Collection(InfrastructureCollection.NAME)]
[Trait("Category", TestCategories.INFRASTRUCTURE)]
public sealed class OutboxTests(InfrastructureFixture fixture) : PostgresTest(fixture)
{
    private static readonly TimeSpan s_lease = TimeSpan.FromMinutes(1);
    private const int MAX_ATTEMPTS = 30;

    [Fact]
    public async Task AuditAndEvents_AreWrittenInOneTransaction()
    {
        await InScopeAsync<IAuditLog>(log => log.RecordAsync(Audit("user.blocked"), [Event("user.blocked", "u1"), Event("user.role_changed", "u1")], CancellationToken.None));

        Assert.Equal(1, await CountAsync("audit_entries"));
        Assert.Equal(2, await CountAsync("outbox_messages"));
    }

    [Fact]
    public async Task EventFailsToWrite_AuditIsNotWritten_Either()
    {
        // Тип события длиннее колонки: запись события падает — журнал не должен остаться без события (и наоборот).
        var tooLong = new OutboxEvent(new string('x', 101), "u1", "{}");

        await Assert.ThrowsAnyAsync<Exception>(() => InScopeAsync<IAuditLog>(log => log.RecordAsync(Audit("user.blocked"), [tooLong], CancellationToken.None)));

        Assert.Equal(0, await CountAsync("audit_entries"));
        Assert.Equal(0, await CountAsync("outbox_messages"));
    }

    [Fact]
    public async Task Claim_TakesOldestPerKey_LaterOfSameKeyWaitsForDelivery()
    {
        await EnqueueAsync(Event("e", "a"), Event("e", "a"), Event("e", "b"));

        IReadOnlyList<OutboxDelivery> first = await ClaimAsync(10, Now);

        Assert.Equal(["a", "b"], [.. first.Select(message => message.Key).Order()]); // из двух сообщений «a» — только первое
        Assert.Equal(first.Count, first.Select(message => message.Sequence).Distinct().Count());
        Assert.Empty(await ClaimAsync(10, Now.AddSeconds(5))); // всё взято в работу (аренда)

        OutboxDelivery headOfA = first.Single(message => message.Key == "a");
        Assert.True(await MarkDeliveredAsync(headOfA, Now));
        OutboxDelivery next = Assert.Single(await ClaimAsync(10, Now.AddSeconds(5)));
        Assert.Equal("a", next.Key);
        Assert.True(next.Sequence > headOfA.Sequence);
    }

    [Fact]
    public async Task Failure_WaitsForNextAttempt_ThenIsRetriedWithSameId()
    {
        await EnqueueAsync(Event("e", "a"));
        OutboxDelivery first = Assert.Single(await ClaimAsync(10, Now));
        Assert.Equal(1, first.Attempt);

        Assert.True(await MarkFailedAsync(first, "нет связи", Now.AddMinutes(5), dead: false, Now));

        Assert.Empty(await ClaimAsync(10, Now.AddMinutes(4)));
        OutboxDelivery again = Assert.Single(await ClaimAsync(10, Now.AddMinutes(6)));
        Assert.Equal(first.Id, again.Id); // получатель отбросит повтор по этому идентификатору
        Assert.Equal(2, again.Attempt);
    }

    [Fact]
    public async Task ExpiredLease_MessageIsTakenAgain_AfterCrash()
    {
        await EnqueueAsync(Event("e", "a"));
        OutboxDelivery crashed = Assert.Single(await ClaimAsync(10, Now));

        Assert.Empty(await ClaimAsync(10, Now.AddSeconds(30))); // аренда ещё идёт: сообщение держит другой экземпляр
        OutboxDelivery recovered = Assert.Single(await ClaimAsync(10, Now.AddMinutes(2))); // тот экземпляр упал — аренда истекла

        Assert.Equal(crashed.Id, recovered.Id);
        Assert.Equal(2, recovered.Attempt);
    }

    [Fact]
    public async Task ConcurrentClaims_NeverTakeTheSameMessageTwice()
    {
        await EnqueueAsync([.. Enumerable.Range(1, 60).Select(i => Event("e", $"key-{i}"))]);

        IReadOnlyList<OutboxDelivery>[] results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ClaimAsync(25, Now)));

        List<Guid> ids = [.. results.SelectMany(batch => batch).Select(message => message.Id)];
        Assert.Equal(60, ids.Count);
        Assert.Equal(60, ids.Distinct().Count());
    }

    [Fact]
    public async Task DeadMessage_StopsBlockingOrder_AndIsCounted()
    {
        await EnqueueAsync(Event("e", "a"), Event("e", "a"));
        OutboxDelivery head = Assert.Single(await ClaimAsync(10, Now));
        Assert.True(await MarkFailedAsync(head, "навсегда", Now.AddMinutes(1), dead: true, Now));

        OutboxDelivery next = Assert.Single(await ClaimAsync(10, Now.AddMinutes(2))); // следующее того же ключа больше не ждёт

        Assert.NotEqual(head.Id, next.Id);
        OutboxState state = await StateAsync(Now.AddMinutes(2));
        Assert.Equal(1, state.Dead);
    }

    [Fact]
    public async Task StaleOwner_CannotMarkRenewOrRelease_AfterLeaseWasTakenOver()
    {
        await EnqueueAsync(Event("e", "a"));
        OutboxDelivery slow = Assert.Single(await ClaimAsync(10, Now));
        OutboxDelivery takeover = Assert.Single(await ClaimAsync(10, Now.AddMinutes(2))); // аренда истекла, сообщение перехвачено
        Assert.Equal(slow.Attempt + 1, takeover.Attempt);

        // «Отставший» экземпляр опоздал: его отметки не применяются и не сбрасывают аренду нового владельца.
        Assert.False(await MarkFailedAsync(slow, "поздно", Now.AddMinutes(3), dead: true, Now.AddMinutes(2)));
        Assert.False(await MarkDeliveredAsync(slow, Now.AddMinutes(2)));
        Assert.False(await InScopeAsync<IOutboxStore, bool>(store => store.RenewLeaseAsync(slow.Id, slow.Attempt, s_lease, Now.AddMinutes(2), CancellationToken.None)));
        await InScopeAsync<IOutboxStore>(store => store.ReleaseAsync(slow.Id, slow.Attempt, CancellationToken.None));

        Assert.Empty(await ClaimAsync(10, Now.AddMinutes(2).AddSeconds(5))); // новый владелец всё ещё держит сообщение
        Assert.True(await MarkDeliveredAsync(takeover, Now.AddMinutes(2)));
    }

    [Fact]
    public async Task RenewLease_KeepsTailOfBatchFromBeingTakenOver()
    {
        await EnqueueAsync(Event("e", "a"));
        OutboxDelivery message = Assert.Single(await ClaimAsync(10, Now));

        Assert.True(await InScopeAsync<IOutboxStore, bool>(store => store.RenewLeaseAsync(message.Id, message.Attempt, s_lease, Now.AddSeconds(50), CancellationToken.None)));

        Assert.Empty(await ClaimAsync(10, Now.AddSeconds(100))); // без продления аренда кончилась бы на 60-й секунде
        Assert.Single(await ClaimAsync(10, Now.AddSeconds(120)));
    }

    [Fact]
    public async Task Release_ReturnsMessageAtOnce_WithoutSpendingAnAttempt()
    {
        await EnqueueAsync(Event("e", "a"));
        OutboxDelivery message = Assert.Single(await ClaimAsync(10, Now));

        await InScopeAsync<IOutboxStore>(store => store.ReleaseAsync(message.Id, message.Attempt, CancellationToken.None));

        OutboxDelivery again = Assert.Single(await ClaimAsync(10, Now)); // сразу, не дожидаясь конца аренды
        Assert.Equal(message.Attempt, again.Attempt); // попытка не потрачена (остановка сервиса — не сбой доставки)
    }

    [Fact]
    public async Task PoisonMessage_ThatKeepsCrashingTheProcess_BecomesDead()
    {
        await EnqueueAsync(Event("e", "a"), Event("e", "a"));
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            // Процесс падает при доставке: сообщение взято, отметки нет. Аренда истекает, попытки сгорают.
            Assert.Single(await InScopeAsync<IOutboxStore, IReadOnlyList<OutboxDelivery>>(store =>
                store.ClaimAsync(10, s_lease, maxAttempts: 3, Now.AddMinutes(attempt * 2), CancellationToken.None)));
        }

        // Четвёртое взятие: попыток у головного сообщения не осталось — оно «мёртвое», а следующее того же ключа идёт дальше.
        OutboxDelivery next = Assert.Single(await InScopeAsync<IOutboxStore, IReadOnlyList<OutboxDelivery>>(store =>
            store.ClaimAsync(10, s_lease, maxAttempts: 3, Now.AddMinutes(8), CancellationToken.None)));
        Assert.Equal(1, next.Attempt);
        Assert.Equal(1, (await StateAsync(Now.AddMinutes(8))).Dead);
    }

    [Fact]
    public async Task WritersOfTheSameKey_AreSerialized_SoSequenceFollowsCommitOrder()
    {
        // Первая транзакция держит блокировку ключа (как писатель, ещё не закоммитивший); вторая запись того же ключа обязана ждать её конца.
        await using NpgsqlConnection holder = await Fixture.OpenDatabaseAsync();
        await using NpgsqlTransaction hold = await holder.BeginTransactionAsync();
        await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended('same-user', 0))", holder, hold))
        {
            await lockCommand.ExecuteNonQueryAsync();
        }

        Task second = InScopeAsync<IAuditLog>(log => log.RecordAsync(Audit("test"), [Event("e", "same-user")], CancellationToken.None));
        Assert.NotSame(second, await Task.WhenAny(second, Task.Delay(500)));
        Assert.Equal(0, await CountAsync("outbox_messages"));

        await hold.CommitAsync();
        await second.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, await CountAsync("outbox_messages"));
    }

    [Fact]
    public async Task WritersOfOtherKeys_DoNotWaitForEachOther()
    {
        await using NpgsqlConnection holder = await Fixture.OpenDatabaseAsync();
        await using NpgsqlTransaction hold = await holder.BeginTransactionAsync();
        await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended('busy-user', 0))", holder, hold))
        {
            await lockCommand.ExecuteNonQueryAsync();
        }

        await InScopeAsync<IAuditLog>(log => log.RecordAsync(Audit("test"), [Event("e", "other-user")], CancellationToken.None)).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, await CountAsync("outbox_messages"));
    }

    [Fact]
    public async Task State_CountsPending_AndAgeOfOldest()
    {
        await EnqueueAsync(Event("e", "a"), Event("e", "b"));

        OutboxState state = await StateAsync(Now.AddSeconds(90));

        Assert.Equal(2, state.Pending);
        Assert.InRange(state.OldestPendingAgeSeconds, 89, 91);
        Assert.Equal(0, state.Dead);
    }

    [Fact]
    public async Task DeleteDelivered_KeepsUndeliveredAndFresh()
    {
        await EnqueueAsync(Event("e", "old"), Event("e", "fresh"), Event("e", "waiting"));
        IReadOnlyList<OutboxDelivery> batch = await ClaimAsync(10, Now);
        await MarkDeliveredAsync(batch.Single(m => m.Key == "old"), Now.AddDays(-10));
        await MarkDeliveredAsync(batch.Single(m => m.Key == "fresh"), Now);

        int deleted = await InScopeAsync<IOutboxStore, int>(store => store.PurgeAsync(Now.AddDays(-7), Now.AddDays(-90), CancellationToken.None));

        Assert.Equal(1, deleted);
        Assert.Equal(2, await CountAsync("outbox_messages"));
    }

    [Fact]
    public async Task Dispatcher_RetriesUntilDelivered_KeepsOrder_AndResumesAfterRestart()
    {
        await EnqueueAsync(Event("user.blocked", "u1"), Event("user.unblocked", "u1"));
        var time = new ManualTime(Now);
        var handler = new FlakyHandler(failFirst: 2);

        // Первый экземпляр: две неудачи подряд; пока пауза не вышла, повторов нет.
        OutboxDispatcher first = Dispatcher(handler, time);
        Assert.Equal(1, await first.DispatchOnceAsync(CancellationToken.None));
        Assert.Equal(0, await first.DispatchOnceAsync(CancellationToken.None));
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await first.DispatchOnceAsync(CancellationToken.None));

        // «Перезапуск»: новый экземпляр диспетчера над той же базой доставляет то, что осталось.
        time.Advance(TimeSpan.FromMinutes(1));
        OutboxDispatcher second = Dispatcher(handler, time);
        int rounds = 0;
        while (handler.Delivered.Count < 2 && rounds++ < 10)
        {
            await second.DispatchOnceAsync(CancellationToken.None);
            time.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.Equal(["user.blocked", "user.unblocked"], handler.Delivered.Select(message => message.Type)); // порядок сохранён
        Assert.Equal(3, handler.Attempts.Count(attempt => attempt.Type == "user.blocked")); // две неудачи и успех
        Assert.Equal(1, handler.Attempts.Select(attempt => attempt.Id).Distinct().Count(id => handler.Attempts.Count(a => a.Id == id) == 3)); // один и тот же Id при повторах
        OutboxState state = await StateAsync(time.GetUtcNow());
        Assert.Equal(0, state.Pending);
    }

    [Fact]
    public async Task Dispatcher_TreatsReceiverTimeoutAsFailure_AndKeepsWorking()
    {
        await EnqueueAsync(Event("user.blocked", "u1"));
        var time = new ManualTime(Now);
        var handler = new TimeoutThenOkHandler();
        OutboxDispatcher dispatcher = Dispatcher(handler, time);

        // Таймаут получателя (TaskCanceledException при живом токене сервиса) — обычный сбой: сообщение вернётся позже, диспетчер не падает.
        Assert.Equal(1, await dispatcher.DispatchOnceAsync(CancellationToken.None));
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await dispatcher.DispatchOnceAsync(CancellationToken.None));

        Assert.Equal(2, handler.Calls);
        Assert.Equal(0, (await StateAsync(time.GetUtcNow())).Pending);
    }

    [Fact]
    public async Task Dispatcher_OnShutdown_ReturnsUnprocessedMessagesWithoutSpendingAttempts()
    {
        await EnqueueAsync(Event("e", "k1"), Event("e", "k2"), Event("e", "k3"));
        var time = new ManualTime(Now);
        using var shutdown = new CancellationTokenSource();
        var handler = new ShutdownOnFirstHandler(shutdown);
        OutboxDispatcher dispatcher = Dispatcher(handler, time);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dispatcher.DispatchOnceAsync(shutdown.Token));

        // Все три вернулись в очередь сразу (без ожидания аренды) и с прежним номером попытки.
        IReadOnlyList<OutboxDelivery> again = await ClaimAsync(10, Now);
        Assert.Equal(3, again.Count);
        Assert.All(again, message => Assert.Equal(1, message.Attempt));
    }

    [Fact]
    public async Task Dispatcher_MarksMessageDead_AfterMaxAttempts()
    {
        await EnqueueAsync(Event("user.blocked", "u1"));
        var time = new ManualTime(Now);
        var handler = new FlakyHandler(failFirst: int.MaxValue);
        OutboxDispatcher dispatcher = Dispatcher(handler, time, maxAttempts: 3);

        for (int i = 0; i < 6; i++)
        {
            await dispatcher.DispatchOnceAsync(CancellationToken.None);
            time.Advance(TimeSpan.FromHours(2));
        }

        Assert.Equal(3, handler.Attempts.Count);
        OutboxState state = await StateAsync(time.GetUtcNow());
        Assert.Equal(1, state.Dead);
        Assert.Equal(0, state.Pending);
    }

    [Fact]
    public async Task AnonymizeUserEvents_EmptiesPhoneAndEmailData_ForThatUserOnly_KeepsOrderAndState()
    {
        Guid user = Guid.CreateVersion7();
        Guid other = Guid.CreateVersion7();
        string subscription = Guid.CreateVersion7().ToString("N");
        string Key(Guid id) => $"{subscription}:{id:N}";
        string Payload(Guid id, string type) => $$$"""{"type":"{{{type}}}","userId":"{{{id}}}","data":{"old":"+79990000111","new":"+79990000777"}}""";
        await EnqueueAsync(
            new OutboxEvent("user.phone_changed", Key(user), Payload(user, "user.phone_changed")),
            new OutboxEvent("user.email_changed", Key(user), Payload(user, "user.email_changed")),
            new OutboxEvent("user.blocked", Key(user), Payload(user, "user.blocked")),
            new OutboxEvent("user.phone_changed", Key(other), Payload(other, "user.phone_changed")));
        OutboxDelivery delivered = (await ClaimAsync(10, Now)).Single(message => message.Key == Key(user));
        Assert.True(await MarkDeliveredAsync(delivered, Now)); // доставленное тоже обезличивается

        int changed = await InScopeAsync<IOutboxStore, int>(store => store.AnonymizeUserEventsAsync(user, CancellationToken.None));

        Assert.Equal(2, changed);
        Assert.Equal(0, await InScopeAsync<IOutboxStore, int>(store => store.AnonymizeUserEventsAsync(user, CancellationToken.None))); // повтор ничего не меняет
        List<(string Type, string Key, string Data, long Sequence)> rows = await PayloadsAsync();
        Assert.Equal("{}", rows.Single(row => row.Type == "user.phone_changed" && row.Key == Key(user)).Data);
        Assert.Equal("{}", rows.Single(row => row.Type == "user.email_changed").Data);
        Assert.Contains("+79990000777", rows.Single(row => row.Type == "user.blocked").Data, StringComparison.Ordinal); // другой тип не трогаем
        Assert.Contains("+79990000777", rows.Single(row => row.Key == Key(other)).Data, StringComparison.Ordinal); // чужие события не трогаем
        Assert.Equal(rows.Select(row => row.Sequence).Order(), rows.Select(row => row.Sequence)); // порядок и число сообщений прежние
        Assert.Equal(4, rows.Count);
        Assert.Single(await ClaimAsync(10, Now.AddSeconds(5)), message => message.Type == "user.email_changed"); // недоставленное доставляется как обычное (теперь с пустым data)
    }

    private async Task<List<(string Type, string Key, string Data, long Sequence)>> PayloadsAsync()
    {
        await using NpgsqlConnection connection = await Fixture.OpenDatabaseAsync();
        await using var command = new NpgsqlCommand("select type, key, payload::text, sequence from auth.outbox_messages order by sequence", connection);
        List<(string, string, string, long)> rows = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            using var json = System.Text.Json.JsonDocument.Parse(reader.GetString(2));
            rows.Add((reader.GetString(0), reader.GetString(1), json.RootElement.GetProperty("data").GetRawText(), reader.GetInt64(3)));
        }

        return rows;
    }

    private OutboxDispatcher Dispatcher(IOutboxHandler handler, TimeProvider time, int maxAttempts = 30) =>
        new(
            Fixture.Services.GetRequiredService<IServiceScopeFactory>(),
            [handler],
            Options.Create(new OutboxOptions { MaxAttempts = maxAttempts, InitialBackoffSeconds = 5, MaxBackoffSeconds = 60, LeaseSeconds = 60 }),
            time,
            new NoOutboxObserver(),
            NullLogger<OutboxDispatcher>.Instance);

    private static OutboxEvent Event(string type, string key) => new(type, key, """{"userId":"x"}""");

    private static AuditEntry Audit(string action) =>
        AuditEntry.Create(Now, action, "user", Guid.CreateVersion7(), "79990000001", "{}", Guid.CreateVersion7(), "admin", "admin", "trace", null);

    private Task EnqueueAsync(params OutboxEvent[] events) =>
        InScopeAsync<IAuditLog>(async log =>
        {
            // Каждое событие — своей записью журнала: порядок номеров в очереди задаёт порядок записи.
            foreach (OutboxEvent outboxEvent in events)
            {
                await log.RecordAsync(Audit("test"), [outboxEvent], CancellationToken.None);
            }
        });

    private Task<IReadOnlyList<OutboxDelivery>> ClaimAsync(int batch, DateTimeOffset now) =>
        InScopeAsync<IOutboxStore, IReadOnlyList<OutboxDelivery>>(store => store.ClaimAsync(batch, s_lease, MAX_ATTEMPTS, now, CancellationToken.None));

    private Task<bool> MarkDeliveredAsync(OutboxDelivery message, DateTimeOffset now) =>
        InScopeAsync<IOutboxStore, bool>(store => store.MarkDeliveredAsync(message.Id, message.Attempt, now, CancellationToken.None));

    private Task<bool> MarkFailedAsync(OutboxDelivery message, string error, DateTimeOffset next, bool dead, DateTimeOffset now) =>
        InScopeAsync<IOutboxStore, bool>(store => store.MarkFailedAsync(message.Id, message.Attempt, error, next, dead, now, CancellationToken.None));

    private Task<OutboxState> StateAsync(DateTimeOffset now) =>
        InScopeAsync<IOutboxStore, OutboxState>(store => store.StateAsync(now, CancellationToken.None));

    private async Task<long> CountAsync(string table)
    {
        // Имя таблицы — только из тестов выше (константы), не ввод пользователя.
        string sql = table switch
        {
            "audit_entries" => "select count(*) from auth.audit_entries",
            "outbox_messages" => "select count(*) from auth.outbox_messages",
            _ => throw new ArgumentOutOfRangeException(nameof(table)),
        };
        await using NpgsqlConnection connection = await Fixture.OpenDatabaseAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan span) => _now += span;
    }

    /// <summary>Получатель: первый вызов — таймаут (TaskCanceledException), дальше принимает.</summary>
    private sealed class TimeoutThenOkHandler : IOutboxHandler
    {
        public int Calls { get; private set; }

        public Task DeliverAsync(OutboxDelivery message, CancellationToken cancellationToken)
        {
            Calls++;
            return Calls == 1 ? Task.FromException(new TaskCanceledException("получатель не ответил за 10 секунд")) : Task.CompletedTask;
        }
    }

    /// <summary>Получатель: на первом сообщении останавливает сервис (отменяет токен) и сам прерывается.</summary>
    private sealed class ShutdownOnFirstHandler(CancellationTokenSource shutdown) : IOutboxHandler
    {
        public async Task DeliverAsync(OutboxDelivery message, CancellationToken cancellationToken)
        {
            await shutdown.CancelAsync();
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Получатель, который не принимает первые failFirst попыток доставки подряд (потом принимает).</summary>
    private sealed class FlakyHandler(int failFirst) : IOutboxHandler
    {
        private int _failures;

        public List<OutboxDelivery> Attempts { get; } = [];

        public List<OutboxDelivery> Delivered { get; } = [];

        public Task DeliverAsync(OutboxDelivery message, CancellationToken cancellationToken)
        {
            Attempts.Add(message);
            if (_failures < failFirst)
            {
                _failures++;
                throw new InvalidOperationException("получатель недоступен");
            }

            Delivered.Add(message);
            return Task.CompletedTask;
        }
    }
}
