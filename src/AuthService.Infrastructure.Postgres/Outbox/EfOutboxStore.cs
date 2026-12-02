using System.Data;
using System.Data.Common;
using AuthService.Core.Abstractions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace AuthService.Infrastructure.Postgres.Outbox;

/// <summary>
/// Очередь доставки в таблице auth.outbox_messages. Взятие в работу — одним запросом <c>FOR UPDATE SKIP LOCKED</c> с арендой: несколько экземпляров
/// сервиса не берут одно сообщение дважды, а упавший экземпляр не держит сообщение вечно. Порядок по ключу — более раннее недоставленное сообщение
/// с тем же ключом не пускает следующее. Владение подтверждается номером попытки: каждое взятие увеличивает <c>attempts</c>, и отметки отстающего
/// экземпляра (аренда истекла, сообщение перехвачено) не применяются.
/// </summary>
internal sealed class EfOutboxStore(AuthDbContext db) : IOutboxStore
{
    private const string OPEN = "delivered_at IS NULL AND dead_at IS NULL";

    // Сообщение, которое после падений процесса уже израсходовало все попытки, — «мёртвое»: иначе ядовитое сообщение роняло бы процесс бесконечно.
    private const string KILL_EXHAUSTED = """
        UPDATE auth.outbox_messages
        SET dead_at = @now, last_error = COALESCE(last_error, 'Попытки исчерпаны: процесс падал во время доставки')
        WHERE delivered_at IS NULL AND dead_at IS NULL AND attempts >= @max AND locked_until IS NOT NULL AND locked_until <= @now
        """;

    // Не больше одного сообщения на ключ за круг: следующее того же ключа ждёт, пока предыдущее не доставлено.
    private const string CLAIM = """
        WITH due AS (
          SELECT m.id FROM auth.outbox_messages m
          WHERE m.delivered_at IS NULL AND m.dead_at IS NULL
            AND m.next_attempt_at <= @now
            AND (m.locked_until IS NULL OR m.locked_until <= @now)
            AND NOT EXISTS (
              SELECT 1 FROM auth.outbox_messages earlier
              WHERE earlier.key = m.key AND earlier.sequence < m.sequence AND earlier.delivered_at IS NULL AND earlier.dead_at IS NULL)
          ORDER BY m.sequence
          LIMIT @batch
          FOR UPDATE OF m SKIP LOCKED)
        UPDATE auth.outbox_messages m
        SET locked_until = @until, attempts = m.attempts + 1
        FROM due WHERE m.id = due.id
        RETURNING m.id, m.sequence, m.type, m.key, m.payload::text, m.created_at, m.attempts
        """;

    public async Task<IReadOnlyList<OutboxDelivery>> ClaimAsync(
        int batchSize, TimeSpan lease, int maxAttempts, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await ExecuteAsync(KILL_EXHAUSTED, cancellationToken, ("now", now), ("max", maxAttempts));
        await using DbCommand command = await CommandAsync(CLAIM, cancellationToken, ("now", now), ("batch", batchSize), ("until", now + lease));
        List<OutboxDelivery> batch = [];
        await using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            batch.Add(new OutboxDelivery(
                reader.GetGuid(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                await reader.GetFieldValueAsync<DateTimeOffset>(5, cancellationToken), reader.GetInt32(6)));
        }

        // Порядок выдачи — по возрасту: ключи разные, порядок между ними не важен, но так предсказуемее.
        return [.. batch.OrderBy(message => message.Sequence)];
    }

    public async Task<bool> MarkDeliveredAsync(Guid id, int attempt, DateTimeOffset now, CancellationToken cancellationToken) =>
        await ExecuteAsync(
            "UPDATE auth.outbox_messages SET delivered_at = @now, locked_until = NULL, last_error = NULL WHERE id = @id AND attempts = @attempt AND delivered_at IS NULL",
            cancellationToken, ("id", id), ("attempt", attempt), ("now", now)) > 0;

    public async Task<bool> MarkFailedAsync(
        Guid id, int attempt, string error, DateTimeOffset nextAttemptAt, bool dead, DateTimeOffset now, CancellationToken cancellationToken) =>
        await ExecuteAsync(
            "UPDATE auth.outbox_messages SET last_error = @error, next_attempt_at = @next, locked_until = NULL, dead_at = CASE WHEN @dead THEN @now ELSE dead_at END "
            + "WHERE id = @id AND attempts = @attempt AND delivered_at IS NULL",
            cancellationToken, ("id", id), ("attempt", attempt), ("error", error), ("next", nextAttemptAt), ("dead", dead), ("now", now)) > 0;

    public async Task<bool> RenewLeaseAsync(Guid id, int attempt, TimeSpan lease, DateTimeOffset now, CancellationToken cancellationToken) =>
        await ExecuteAsync(
            "UPDATE auth.outbox_messages SET locked_until = @until WHERE id = @id AND attempts = @attempt AND delivered_at IS NULL AND dead_at IS NULL",
            cancellationToken, ("id", id), ("attempt", attempt), ("until", now + lease)) > 0;

    public async Task ReleaseAsync(Guid id, int attempt, CancellationToken cancellationToken) =>
        await ExecuteAsync(
            "UPDATE auth.outbox_messages SET locked_until = NULL, attempts = attempts - 1 WHERE id = @id AND attempts = @attempt AND delivered_at IS NULL AND dead_at IS NULL",
            cancellationToken, ("id", id), ("attempt", attempt));

    // Ключ события пользователя — «{подписка:N}:{пользователь:N}» (UserEvents.BuildAsync): по нему находим события человека у всех подписок.
    public async Task<int> AnonymizeUserEventsAsync(Guid userId, CancellationToken cancellationToken) =>
        await ExecuteAsync(
            "UPDATE auth.outbox_messages SET payload = jsonb_set(payload, '{data}', '{}'::jsonb) "
            + "WHERE type IN ('user.phone_changed', 'user.email_changed') AND key LIKE @key AND payload ? 'data' AND payload -> 'data' <> '{}'::jsonb",
            cancellationToken, ("key", $"%:{userId:N}"));

    public async Task<OutboxState> StateAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using DbCommand command = await CommandAsync(
            $"""
             SELECT count(*) FILTER (WHERE {OPEN}),
                    COALESCE(EXTRACT(EPOCH FROM (@now - min(created_at) FILTER (WHERE {OPEN}))), 0)::float8,
                    count(*) FILTER (WHERE dead_at IS NOT NULL)
             FROM auth.outbox_messages
             """,
            cancellationToken, ("now", now));
        await using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return new OutboxState(reader.GetInt64(0), reader.GetDouble(1), reader.GetInt64(2));
    }

    public async Task<int> PurgeAsync(DateTimeOffset deliveredBefore, DateTimeOffset deadBefore, CancellationToken cancellationToken) =>
        await ExecuteAsync(
            "DELETE FROM auth.outbox_messages WHERE (delivered_at IS NOT NULL AND delivered_at < @delivered) OR (dead_at IS NOT NULL AND dead_at < @dead)",
            cancellationToken, ("delivered", deliveredBefore), ("dead", deadBefore));

    private async Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using DbCommand command = await CommandAsync(sql, cancellationToken, parameters);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    // SQL — только константы этого класса, значения — параметрами: ввода пользователя в тексте запроса нет.
#pragma warning disable CA2100
    private async Task<DbCommand> CommandAsync(string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        DbConnection connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter(name, value) { NpgsqlDbType = TypeOf(value) });
        }

        return command;
    }
#pragma warning restore CA2100

    private static NpgsqlDbType TypeOf(object value) => value switch
    {
        DateTimeOffset => NpgsqlDbType.TimestampTz,
        Guid => NpgsqlDbType.Uuid,
        int => NpgsqlDbType.Integer,
        bool => NpgsqlDbType.Boolean,
        _ => NpgsqlDbType.Text,
    };
}
