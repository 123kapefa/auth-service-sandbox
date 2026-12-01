namespace AuthService.Domain.AccountDeletion;

/// <summary>Состояние запроса на удаление аккаунта.</summary>
public enum AccountDeletionStatus
{
    /// <summary>Ждём срока: аккаунт работает как обычно, человек может отменить.</summary>
    Pending,

    /// <summary>Человек отменил запрос до срока.</summary>
    Cancelled,

    /// <summary>Аккаунт удалён.</summary>
    Completed,

    /// <summary>К сроку человек оказался единственным админом приложения: аккаунт не удалён, запрос остановлен.</summary>
    Blocked,
}

/// <summary>
/// Запрос человека на удаление своего аккаунта (15.3). В записи нет ни телефона, ни почты, ни имени — только идентификатор человека,
/// даты и состояние, поэтому запись можно хранить и после удаления аккаунта (срок хранения решает 15.4).
/// Переходы состояния делает хранилище одним атомарным обновлением: отмена и удаление по сроку не пройдут оба.
/// </summary>
public sealed class AccountDeletionRequest
{
    private AccountDeletionRequest()
    {
    }

    public Guid Id { get; private set; }

    /// <summary>Чей аккаунт (sub в Keycloak).</summary>
    public Guid UserId { get; private set; }

    public DateTimeOffset RequestedAt { get; private set; }

    /// <summary>Не раньше этого времени аккаунт удаляется.</summary>
    public DateTimeOffset ScheduledAt { get; private set; }

    public AccountDeletionStatus Status { get; private set; }

    /// <summary>Когда запрос перестал ждать: отменён, выполнен или остановлен.</summary>
    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>Приложения (clientId), где человек последний админ, — причина остановки (<see cref="AccountDeletionStatus.Blocked"/>).</summary>
    public IReadOnlyList<string> BlockedApps { get; private set; } = [];

    /// <summary>Запрос взят в работу фоновым обработчиком до этого времени: другая реплика его не возьмёт, а отмена ждёт.</summary>
    public DateTimeOffset? LockedUntil { get; private set; }

    /// <summary>
    /// Сколько раз запрос брали в работу. Номер последнего взятия — подтверждение владения: продлить аренду, начать удаление и вернуть в очередь может только тот,
    /// кто взял запрос последним (отстающая реплика с истёкшей арендой ничего не применит). Он же — основа паузы после сбоев.
    /// </summary>
    public int Attempts { get; private set; }

    /// <summary>Пауза после сбоя: раньше этого времени запрос не берётся, чтобы стабильно падающие запросы не вытесняли остальные.</summary>
    public DateTimeOffset? NextAttemptAt { get; private set; }

    /// <summary>
    /// Когда обработчик перешёл точку невозврата (сейчас начнёт удалять пользователя в Keycloak). С этого момента отмена запрещена даже после истечения
    /// аренды: запрос обязан дойти до конца (удалить, поставить событие, отметить выполненным), иначе человек оказался бы «отменившим» уже удалённый аккаунт.
    /// </summary>
    public DateTimeOffset? StartedAt { get; private set; }

    public static AccountDeletionRequest Create(Guid userId, DateTimeOffset now, TimeSpan grace)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("User id is required.", nameof(userId));
        }

        // Postgres хранит микросекунды: отбрасываем десятые доли, чтобы ответ на запрос и прочитанное из базы совпадали.
        now = new DateTimeOffset(now.Ticks - (now.Ticks % 10), now.Offset);
        return new AccountDeletionRequest
        {
            Id = Guid.CreateVersion7(now),
            UserId = userId,
            RequestedAt = now,
            ScheduledAt = now + grace,
            Status = AccountDeletionStatus.Pending,
        };
    }
}
