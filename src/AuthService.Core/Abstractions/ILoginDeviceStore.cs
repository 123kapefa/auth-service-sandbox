using AuthService.Domain.Sessions;

namespace AuthService.Core.Abstractions;

/// <summary>Устройства, с которых начаты сессии (таблица auth.login_devices).</summary>
public interface ILoginDeviceStore
{
    /// <summary>Записать устройство сессии; уже записанную (второй вход в той же сессии) не трогает. true — запись новая, false — сессия уже была записана.</summary>
    Task<bool> RecordAsync(LoginDevice device, CancellationToken cancellationToken);

    /// <summary>User-Agent по Id сессий пользователя; сессий без записи (или чужих) в ответе нет.</summary>
    Task<IReadOnlyDictionary<string, string?>> GetUserAgentsAsync(
        Guid userId,
        IReadOnlyCollection<string> sessionIds,
        CancellationToken cancellationToken);

    /// <summary>
    /// User-Agent прежних входов человека с <paramref name="since"/> (17.2): по ним узнаётся, было ли такое устройство раньше. Запись текущей сессии
    /// (<paramref name="exceptSessionId"/>) не входит. Вход без User-Agent даёт null в списке (сам факт прежнего входа тоже важен).
    /// </summary>
    Task<IReadOnlyList<string?>> GetKnownUserAgentsAsync(
        Guid userId,
        DateTimeOffset since,
        string exceptSessionId,
        CancellationToken cancellationToken);

    /// <summary>Сколько уведомлений о новом устройстве отправлено человеку с <paramref name="since"/> (17.2).</summary>
    Task<int> CountNoticesAsync(Guid userId, DateTimeOffset since, CancellationToken cancellationToken);

    /// <summary>Отметить, что по входу сессии отправлено уведомление (17.2).</summary>
    Task MarkNoticeSentAsync(string sessionId, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>Удалить все устройства сессий человека (удаление аккаунта, 15.3); возвращает, сколько удалено.</summary>
    Task<int> DeleteForUserAsync(Guid userId, CancellationToken cancellationToken);
    /// <summary>
    /// Срок хранения (15.4): удалить не больше <paramref name="batchSize"/> устройств, записанных до <paramref name="before"/> (запись — один вход, одна сессия;
    /// отдельного «последнего входа» нет); возвращает, сколько удалено.
    /// </summary>
    Task<int> PurgeAsync(DateTimeOffset before, int batchSize, CancellationToken cancellationToken);
}
