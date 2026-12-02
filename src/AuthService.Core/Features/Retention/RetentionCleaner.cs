using AuthService.Core.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuthService.Core.Features.Retention;

/// <summary>
/// Один круг очистки (15.4): по каждому виду данных, у которого срок задан (больше 0), удаляет пачками записи старше срока, пока они есть. Сбой одного вида
/// (база, тайм-аут) не мешает остальным и не останавливает обработчик — следующий круг повторит. Очистка журнала действий сама в журнал не пишет
/// (иначе она кормила бы сама себя): только счётчик <c>auth_retention_deleted_total{kind}</c> и запись в журнале сервиса, без персональных данных.
/// Идемпотентна: две реплики одновременно просто делят строки — удаляется то, что ещё есть, и считается то, что удалил этот вызов.
/// </summary>
public sealed partial class RetentionCleaner(
    IAuditLog audit,
    ILoginDeviceStore devices,
    IInvitationStore invitations,
    IAccountDeletionStore accountDeletions,
    IOptions<RetentionOptions> options,
    RetentionState state,
    TimeProvider time,
    ILogger<RetentionCleaner> logger)
{
    private readonly RetentionOptions _options = options.Value;

    /// <summary>Выполнить круг; возвращает, сколько удалено по видам (только те виды, у которых срок включён).</summary>
    public async Task<IReadOnlyDictionary<string, int>> RunAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        int batch = _options.BatchSize;
        var result = new Dictionary<string, int>(StringComparer.Ordinal);

        if (_options.AuditDays > 0)
        {
            DateTimeOffset before = now - TimeSpan.FromDays(_options.AuditDays);
            await CleanAsync(RetentionKinds.AUDIT, now, result, () => audit.PurgeAsync(before, batch, cancellationToken), cancellationToken);
        }

        if (_options.LoginDeviceDays > 0)
        {
            DateTimeOffset before = now - TimeSpan.FromDays(_options.LoginDeviceDays);
            await CleanAsync(RetentionKinds.LOGIN_DEVICES, now, result, () => devices.PurgeAsync(before, batch, cancellationToken), cancellationToken);
        }

        if (_options.InvitationDays > 0)
        {
            DateTimeOffset before = now - TimeSpan.FromDays(_options.InvitationDays);
            await CleanAsync(RetentionKinds.INVITATIONS, now, result, () => invitations.PurgeFinishedAsync(before, batch, cancellationToken), cancellationToken);
        }

        if (_options.AccountDeletionDays > 0 || _options.AccountDeletionBlockedDays > 0)
        {
            // Завершённые и остановленные — свои сроки; выключенный срок — граница «до начала времён» (ничего не подходит).
            DateTimeOffset finishedBefore = Cutoff(_options.AccountDeletionDays, now);
            DateTimeOffset blockedBefore = Cutoff(_options.AccountDeletionBlockedDays, now);
            await CleanAsync(
                RetentionKinds.ACCOUNT_DELETIONS, now, result, () => accountDeletions.PurgeFinishedAsync(finishedBefore, blockedBefore, batch, cancellationToken), cancellationToken);
        }

        return result;
    }

    private static DateTimeOffset Cutoff(int days, DateTimeOffset now) => days > 0 ? now - TimeSpan.FromDays(days) : DateTimeOffset.UnixEpoch;

    private async Task CleanAsync(string kind, DateTimeOffset now, Dictionary<string, int> result, Func<Task<int>> purgeBatch, CancellationToken cancellationToken)
    {
        int deleted = 0;
        bool failed = false;
        try
        {
            int round;
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                round = await purgeBatch();
                deleted += round;
            }
            while (round >= _options.BatchSize);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Сколько успело удалиться до сбоя — учтено ниже; остальное доберёт следующий круг. «Последней очисткой» сбой не считаем:
            // иначе в админке неделями стояло бы «очищено только что», пока очистка не работает.
            LogFailed(logger, exception, kind);
            failed = true;
        }

        result[kind] = deleted;
        if (!failed)
        {
            state.Record(kind, now, deleted);
        }

        if (deleted > 0)
        {
            AuthMetrics.RetentionDeleted(kind, deleted);
            LogDeleted(logger, kind, deleted);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Очистка по сроку хранения: {Kind} — удалено {Count}.")]
    private static partial void LogDeleted(ILogger logger, string kind, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Очистка по сроку хранения: {Kind} — не вышло, следующий круг повторит.")]
    private static partial void LogFailed(ILogger logger, Exception exception, string kind);
}
