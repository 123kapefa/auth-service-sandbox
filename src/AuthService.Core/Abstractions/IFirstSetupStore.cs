using AuthService.Domain.FirstSetup;

namespace AuthService.Core.Abstractions;

/// <summary>Чем кончилась проверка кода первичной настройки.</summary>
public enum FirstSetupAttempt
{
    /// <summary>Код верный; попытка израсходована.</summary>
    Accepted,

    /// <summary>Код неверный.</summary>
    Wrong,

    /// <summary>Лимит попыток исчерпан: до нового выпуска (перезапуска) проверка закрыта, даже верный код не пройдёт.</summary>
    Locked,

    /// <summary>Срок кода вышел.</summary>
    Expired,

    /// <summary>Настройка закрыта или кода нет.</summary>
    Closed,
}

/// <summary>Состояние первичной настройки (таблица auth.first_setup, одна строка, ADR 0035). Каждое изменение — одно атомарное обновление.</summary>
public interface IFirstSetupStore
{
    /// <summary>Выпуск: строка заменяется целиком (новый хеш, срок, попытки 0, не закрыта). Прежний код перестаёт работать.</summary>
    Task IssueAsync(string codeHash, DateTimeOffset now, TimeSpan lifetime, CancellationToken cancellationToken);

    /// <summary>
    /// Проверка кода. Попытка расходуется атомарно до сравнения (параллельный перебор не обходит лимит), сравнение — за постоянное время.
    /// Верный код попытку тоже расходует.
    /// </summary>
    Task<FirstSetupAttempt> TryAttemptAsync(string codeHash, DateTimeOffset now, int maxAttempts, CancellationToken cancellationToken);

    /// <summary>Закрыть настройку (админ создан или уже есть). Закрытая строка кода не принимает; новый выпуск откроет снова.</summary>
    Task CloseAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Занять создание админа: открытая настройка закрывается одним обновлением, и только один из одновременных запросов получает true. Остальные видят
    /// «закрыто». Не получилось создать админа — <see cref="ReleaseAsync"/> открывает настройку снова.
    /// </summary>
    Task<bool> TryClaimAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Вернуть занятую настройку (создание не удалось): снова открыта, если не просрочена. Попытки не возвращаются.</summary>
    Task ReleaseAsync(CancellationToken cancellationToken);

    /// <summary>Настройка открыта: код выпущен, не закрыт и не просрочен.</summary>
    Task<bool> IsOpenAsync(DateTimeOffset now, CancellationToken cancellationToken);
}
