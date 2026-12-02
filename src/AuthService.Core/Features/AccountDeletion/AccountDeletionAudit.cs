using System.Diagnostics;
using System.Text.Json;
using AuthService.Core.Abstractions;
using AuthService.Domain.AuditLog;
using Microsoft.Extensions.Logging;

namespace AuthService.Core.Features.AccountDeletion;

/// <summary>
/// Запись журнала об удалении аккаунта (15.3). Только идентификатор: ни телефона, ни почты, ни имени ни в объекте, ни в исполнителе, ни в подробностях
/// (исполнитель — сам человек, его id; обычный <c>AdminAudit</c> пишет логин и телефон, поэтому здесь свой путь). «По возможности», как весь журнал:
/// не записалось — действие выполнено, сбой уходит в лог и метрику.
/// </summary>
public sealed partial class AccountDeletionAudit(IAuditLog log, TimeProvider timeProvider, ILogger<AccountDeletionAudit> logger)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <param name="action">AuditActions.ACCOUNT_DELETION_*.</param>
    /// <param name="userId">Чей аккаунт; он же исполнитель, если действие его (<paramref name="byPerson"/>).</param>
    /// <param name="changes">Подробности без персональных данных.</param>
    /// <param name="byPerson">Действие человека (запросил, отменил) или системы по сроку (удалён, остановлен).</param>
    public async Task RecordAsync(string action, Guid userId, object changes, bool byPerson, CancellationToken cancellationToken)
    {
        AuditEntry entry = AuditEntry.Create(
            timeProvider.GetUtcNow(),
            action,
            AuditActions.USER_OBJECT,
            userId,
            objectName: null,
            JsonSerializer.Serialize(changes, _json),
            actorId: byPerson ? userId : null,
            actorName: null,
            actorRole: null,
            Activity.Current?.TraceId.ToString());
        try
        {
            await log.RecordAsync(entry, [], cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AuthMetrics.AuditWriteFailed();
            LogNotRecorded(logger, action, userId, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Audit entry {Action} for object {ObjectId} was not recorded")]
    private static partial void LogNotRecorded(ILogger logger, string action, Guid objectId, Exception exception);
}
