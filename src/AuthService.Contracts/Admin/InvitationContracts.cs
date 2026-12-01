namespace AuthService.Contracts.Admin;

/// <summary>Приглашение сотрудника в приложение (без токена ссылки: его знает только тот, кому её передали).</summary>
/// <param name="Id">Id приглашения.</param>
/// <param name="ClientId">Приложение, роли которого выдаются.</param>
/// <param name="Roles">Роли приложения, которые получит приглашённый.</param>
/// <param name="Channel">Куда приглашён: email или phone.</param>
/// <param name="Address">Почта или номер (цифры).</param>
/// <param name="Status">pending (ожидает), accepted (принято), revoked (отозвано), expired (просрочено).</param>
/// <param name="CreatedAt">Когда создано.</param>
/// <param name="ExpiresAt">До какого времени ссылка действует.</param>
/// <param name="InvitedBy">Кто пригласил (sub).</param>
/// <param name="InvitedByName">Как его звали при приглашении (телефон из токена).</param>
/// <param name="AcceptedAt">Когда принято.</param>
public sealed record InvitationResponse(
    Guid Id,
    string ClientId,
    IReadOnlyList<string> Roles,
    string Channel,
    string Address,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    Guid? InvitedBy,
    string? InvitedByName,
    DateTimeOffset? AcceptedAt);

/// <summary>
/// Приглашение создано или ссылка обновлена. Ссылка показывается один раз: в базе хранится только хеш токена, восстановить её нельзя —
/// потерянную ссылку заменяет «отправить заново».
/// </summary>
/// <param name="Invitation">Приглашение.</param>
/// <param name="Link">Ссылка для приглашённого: …/auth/invite/{token}.</param>
/// <param name="Delivery">
/// Как доставлена ссылка: manual — сервис её не отправляет, администратор передаёт сам (письма и SMS по произвольному адресу
/// плагин Keycloak пока не умеет).
/// </param>
public sealed record IssuedInvitationResponse(InvitationResponse Invitation, string Link, string Delivery);

/// <summary>POST /auth/admin/apps/{clientId}/invitations — пригласить сотрудника.</summary>
/// <param name="Channel">email или phone.</param>
/// <param name="Address">Почта или номер телефона (с кодом страны).</param>
/// <param name="Roles">Роли приложения (не пусто).</param>
/// <param name="ExpiresInDays">Сколько дней ссылка действует (1–30); по умолчанию — настройка сервиса, 7.</param>
public sealed record CreateInvitationRequest(string? Channel, string? Address, IReadOnlyList<string>? Roles, int? ExpiresInDays = null);
