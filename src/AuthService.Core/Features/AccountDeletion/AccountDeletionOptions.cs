namespace AuthService.Core.Features.AccountDeletion;

/// <summary>Секция AccountDeletion: сколько ждём после запроса на удаление аккаунта и как часто фоновый обработчик ищет запросы, срок которых вышел (15.3).</summary>
public sealed class AccountDeletionOptions
{
    public const string SECTION_NAME = "AccountDeletion";

    /// <summary>Сколько дней после запроса аккаунт ещё работает и удаление можно отменить (по умолчанию 14; меньше 1 считается как 1).</summary>
    public int GraceDays { get; set; } = 14;

    /// <summary>Как часто, секунды, искать запросы, срок которых вышел; 0 выключает фоновое удаление (запросы копятся).</summary>
    public int PollSeconds { get; set; } = 60;

    /// <summary>Сколько запросов брать за один круг.</summary>
    public int BatchSize { get; set; } = 20;

    /// <summary>Сколько секунд запрос держит взявший его экземпляр: упал — по истечении возьмёт другой.</summary>
    public int LeaseSeconds { get; set; } = 300;

    public TimeSpan Grace => TimeSpan.FromDays(Math.Max(1, GraceDays));
}
