namespace AuthService.Contracts.Me;

/// <summary>Запрос на удаление своего аккаунта: человек подтверждает, что понимает последствия.</summary>
/// <param name="Confirmed">true — подтверждаю удаление (без этого запрос отклоняется).</param>
public sealed record RequestAccountDeletionRequest(bool? Confirmed);

/// <summary>Удаление аккаунта: состояние запроса.</summary>
/// <param name="Status">
/// none — запроса нет (или он отменён или уже выполнен); pending — удаление запланировано, пока аккаунт работает как обычно;
/// blocked — к сроку удаление остановлено: человек единственный админ приложения (BlockedApps).
/// </param>
/// <param name="RequestedAt">Когда запрошено; null — запроса нет.</param>
/// <param name="ScheduledAt">Когда аккаунт будет удалён; null — не запланировано.</param>
/// <param name="GraceDays">Сколько дней ждём после запроса (настройка сервиса AccountDeletion:GraceDays).</param>
/// <param name="BlockedApps">Приложения, где человек последний админ (только при blocked): сначала передайте права.</param>
public sealed record AccountDeletionResponse(
    string Status,
    DateTimeOffset? RequestedAt,
    DateTimeOffset? ScheduledAt,
    int GraceDays,
    IReadOnlyList<string> BlockedApps);
