using AuthService.Domain.Sessions;

namespace AuthService.Core.Abstractions;

/// <summary>Устройства, с которых начаты сессии (таблица auth.login_devices).</summary>
public interface ILoginDeviceStore
{
    /// <summary>Записать устройство сессии; уже записанную (второй вход в той же сессии) не трогает.</summary>
    Task RecordAsync(LoginDevice device, CancellationToken cancellationToken);

    /// <summary>User-Agent по Id сессий пользователя; сессий без записи (или чужих) в ответе нет.</summary>
    Task<IReadOnlyDictionary<string, string?>> GetUserAgentsAsync(
        Guid userId,
        IReadOnlyCollection<string> sessionIds,
        CancellationToken cancellationToken);

    /// <summary>Удалить все устройства сессий человека (удаление аккаунта, 15.3); возвращает, сколько удалено.</summary>
    Task<int> DeleteForUserAsync(Guid userId, CancellationToken cancellationToken);
    /// <summary>
    /// Срок хранения (15.4): удалить не больше <paramref name="batchSize"/> устройств, записанных до <paramref name="before"/> (запись — один вход, одна сессия;
    /// отдельного «последнего входа» нет); возвращает, сколько удалено.
    /// </summary>
    Task<int> PurgeAsync(DateTimeOffset before, int batchSize, CancellationToken cancellationToken);
}
