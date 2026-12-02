namespace AuthService.Core.Abstractions;

/// <summary>Событие, которое нужно записать в очередь доставки вместе с записью журнала (одна транзакция).</summary>
/// <param name="Type">Тип события (user.blocked…).</param>
/// <param name="Key">Ключ порядка: события одного ключа доставляются по очереди.</param>
/// <param name="PayloadJson">Содержимое — JSON.</param>
public sealed record OutboxEvent(string Type, string Key, string PayloadJson);

/// <summary>Сообщение, взятое в доставку. <see cref="Id"/> не меняется при повторах — получатель отбрасывает повтор по нему.</summary>
public sealed record OutboxDelivery(Guid Id, long Sequence, string Type, string Key, string PayloadJson, DateTimeOffset CreatedAt, int Attempt);

/// <summary>Состояние очереди для метрик: сколько ждёт, как давно ждёт самое старое, сколько признано недоставляемым.</summary>
public sealed record OutboxState(long Pending, double OldestPendingAgeSeconds, long Dead);

/// <summary>
/// Получатель сообщений очереди (вебхуки, брокер). Не получилось доставить — бросить исключение: сообщение вернётся в очередь и придёт снова.
/// Доставка «хотя бы раз»: получатель обязан быть идемпотентным (повтор приходит с тем же <see cref="OutboxDelivery.Id"/>).
/// </summary>
public interface IOutboxHandler
{
    Task DeliverAsync(OutboxDelivery message, CancellationToken cancellationToken);
}

/// <summary>
/// Хранилище очереди: берёт сообщения в работу, отмечает результат, считает состояние. Владение сообщением подтверждается номером попытки
/// (<see cref="OutboxDelivery.Attempt"/>): каждое взятие в работу увеличивает его, поэтому «отстающий» экземпляр, у которого аренда истекла и сообщение
/// перехватил другой, ничего не может отметить, продлить или вернуть (методы возвращают false).
/// </summary>
public interface IOutboxStore
{
    /// <summary>
    /// Взять до <paramref name="batchSize"/> сообщений, которые пора доставлять: срок попытки наступил, никто их не держит, и нет более раннего
    /// недоставленного сообщения с тем же ключом. Взятое держится <paramref name="lease"/>: не успели отметить — по истечении его возьмёт любой экземпляр.
    /// Сообщения, у которых после падений процесса исчерпаны <paramref name="maxAttempts"/> попыток, признаются «мёртвыми» и не берутся (ядовитое
    /// сообщение не должно ронять процесс бесконечно).
    /// </summary>
    Task<IReadOnlyList<OutboxDelivery>> ClaimAsync(int batchSize, TimeSpan lease, int maxAttempts, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Доставлено. false — сообщением уже владеет другой экземпляр (аренда истекла), отметка не применена.</summary>
    Task<bool> MarkDeliveredAsync(Guid id, int attempt, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Не доставлено: следующая попытка не раньше <paramref name="nextAttemptAt"/>; <paramref name="dead"/> — больше не пробовать (порядок перестаёт ждать).</summary>
    Task<bool> MarkFailedAsync(Guid id, int attempt, string error, DateTimeOffset nextAttemptAt, bool dead, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Продлить аренду на <paramref name="lease"/> (пачка доставляется по одному, и хвост не должен потерять аренду); false — сообщение уже перехвачено.</summary>
    Task<bool> RenewLeaseAsync(Guid id, int attempt, TimeSpan lease, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Вернуть непрочитанное сообщение в очередь без траты попытки (остановка сервиса): другой экземпляр возьмёт его сразу, а не после аренды.</summary>
    Task ReleaseAsync(Guid id, int attempt, CancellationToken cancellationToken);

    /// <summary>
    /// Обезличить события человека в очереди (удаление аккаунта, 15.3): у <c>user.phone_changed</c> и <c>user.email_changed</c> содержимое <c>data</c>
    /// (старый и новый номер или почта) заменяется на <c>{}</c> — в любом состоянии, и у недоставленных, и у доставленных, и у «мёртвых». Сообщение,
    /// его id, тип, ключ и порядок остаются: диспетчер доставляет такое сообщение как обычное (подписчик узнаёт, что смена была, но не значения).
    /// Возвращает, сколько сообщений изменено.
    /// </summary>
    Task<int> AnonymizeUserEventsAsync(Guid userId, CancellationToken cancellationToken);

    Task<OutboxState> StateAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Удалить доставленные сообщения старше <paramref name="deliveredBefore"/> и «мёртвые» старше <paramref name="deadBefore"/>; возвращает, сколько удалено.</summary>
    Task<int> PurgeAsync(DateTimeOffset deliveredBefore, DateTimeOffset deadBefore, CancellationToken cancellationToken);
}

/// <summary>Куда сообщить о состоянии очереди (метрики). Без наблюдателя очередь работает так же.</summary>
public interface IOutboxObserver
{
    void Updated(OutboxState state);
}
