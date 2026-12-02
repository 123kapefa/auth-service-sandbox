using AuthService.Domain.Invitations;

namespace AuthService.Core.Abstractions;

/// <summary>
/// Приглашения сотрудников (таблица auth.invitations, 14.7). Каждый переход состояния — одно атомарное обновление с условием
/// на прежнее состояние: два одновременных принятия или принятие вместе с отзывом дают победителя ровно одному.
/// </summary>
public interface IInvitationStore
{
    /// <summary>Добавить. false — у этого адреса в приложении уже есть ожидающее приглашение (уникальный индекс, гонка двух созданий).</summary>
    Task<bool> AddAsync(Invitation invitation, CancellationToken cancellationToken);

    Task<Invitation?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>По хешу токена ссылки (SHA-256).</summary>
    Task<Invitation?> FindByTokenHashAsync(string tokenHash, CancellationToken cancellationToken);

    /// <summary>Ожидающее приглашение адреса в приложении (срок может быть уже истёкшим).</summary>
    Task<Invitation?> FindPendingAsync(string clientId, InvitationChannel channel, string address, CancellationToken cancellationToken);

    /// <summary>Приглашения приложения, новые сверху (не больше limit).</summary>
    Task<IReadOnlyList<Invitation>> ListAsync(string clientId, int limit, CancellationToken cancellationToken);

    /// <summary>Ожидает → принято, если срок не истёк. false — приглашение уже не ожидает или просрочено.</summary>
    Task<bool> TryAcceptAsync(Guid id, Guid userId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Принято → снова ожидает: роль выдать не удалось, человек может повторить. Только для принявшего userId.</summary>
    Task<bool> TryReopenAsync(Guid id, Guid userId, CancellationToken cancellationToken);

    /// <summary>Ожидает → отозвано. false — приглашение уже не ожидает.</summary>
    Task<bool> TryRevokeAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Ожидает с истёкшим сроком → просрочено. true — перевод сделан именно этим вызовом (счётчик «просрочено» считает один раз).</summary>
    Task<bool> TryExpireAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Новая ссылка: новый хеш токена и срок; ожидающее или просроченное приглашение снова ожидает. Прежняя ссылка перестаёт работать.
    /// false — приглашение принято, отозвано, либо на этот адрес уже есть другое ожидающее.
    /// </summary>
    Task<bool> TryRenewAsync(Guid id, string tokenHash, DateTimeOffset expiresAt, CancellationToken cancellationToken);

    /// <summary>
    /// Удаление аккаунта человека (15.3): удалить приглашения на его адреса (<paramref name="addresses"/> в приведённом виде) и принятые им,
    /// а у приглашений, которые создал он, стереть имя пригласившего. Возвращает id удалённых приглашений — по ним обезличивается журнал.
    /// </summary>
    Task<IReadOnlyList<Guid>> EraseForPersonAsync(Guid userId, IReadOnlyCollection<string> addresses, CancellationToken cancellationToken);
    /// <summary>
    /// Срок хранения (15.4): удалить не больше <paramref name="batchSize"/> приглашений, перешедших в конечный статус до <paramref name="before"/>: принятые
    /// (по времени принятия), отозванные (по времени отзыва), просроченные (по сроку действия ссылки). Ожидающие, срок которых не вышел, не трогаются.
    /// Возвращает, сколько удалено.
    /// </summary>
    Task<int> PurgeFinishedAsync(DateTimeOffset before, int batchSize, CancellationToken cancellationToken);
}
