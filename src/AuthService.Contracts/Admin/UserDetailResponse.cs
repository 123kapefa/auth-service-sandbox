namespace AuthService.Contracts.Admin;

/// <summary>Карточка пользователя для админки.</summary>
/// <param name="Id">Id пользователя.</param>
/// <param name="Username">Логин: номер цифрами или почта.</param>
/// <param name="Phone">Телефон с «+», если есть.</param>
/// <param name="Email">Почта, если есть.</param>
/// <param name="Role">Роли сотрудника через запятую или customer.</param>
/// <param name="AvailableRoles">Режимы, доступные пользователю; customer — всегда.</param>
/// <param name="ActiveMode">Активный режим.</param>
/// <param name="CreatedAt">Когда создан.</param>
/// <param name="IsRestricted">Заблокирован.</param>
/// <param name="RestrictionReason">Причина блокировки, если указана.</param>
/// <param name="RestrictedAt">Когда заблокирован.</param>
/// <param name="HasPassword">Задан ли пароль.</param>
/// <param name="LastLoginAt">Последний вход (события Keycloak хранятся 30 дней; раньше — null).</param>
/// <param name="HasTwoFactor">Включена ли 2FA (приложение-аутентификатор или коды восстановления).</param>
/// <param name="Consent">Согласие на обработку персональных данных; null — не давал.</param>
/// <param name="DeletionScheduledAt">Человек запросил удаление аккаунта: когда он будет удалён; null — не запрашивал.</param>
/// <param name="Passkeys">Ключи доступа человека: только подписи и даты (ни публичных ключей, ни Id, ни секретов); нет ключей — пустой список.</param>
/// <param name="RecoveryCodes">Набор кодов восстановления: когда создан и сколько кодов осталось; null — набора нет.</param>
/// <param name="OwnerProtected">Защищённый владелец проекта (ADR 0035): другие админы не могут менять его доступ, блокировать его и сбрасывать пароль и второй фактор; метку ставит и снимает только скрипт на сервере.</param>
/// <param name="SecondFactorRequired">Второй фактор обязателен по роли: проект включил требование (second-factor-settings), а у человека есть роль с правами управления (users.roles.manage, roles.manage). Есть ли фактор, видно по HasTwoFactor и Passkeys.</param>
public sealed record UserDetailResponse(
    Guid Id,
    string Username,
    string? Phone,
    string? Email,
    string Role,
    IReadOnlyList<string> AvailableRoles,
    string? ActiveMode,
    DateTimeOffset CreatedAt,
    bool IsRestricted,
    string? RestrictionReason,
    DateTimeOffset? RestrictedAt,
    bool HasPassword,
    DateTimeOffset? LastLoginAt,
    bool HasTwoFactor,
    UserConsentResponse? Consent = null,
    DateTimeOffset? DeletionScheduledAt = null,
    IReadOnlyList<UserPasskeyResponse>? Passkeys = null,
    UserRecoveryCodesResponse? RecoveryCodes = null,
    bool SecondFactorRequired = false,
    bool OwnerProtected = false);

/// <summary>Ключ доступа человека в карточке: подпись, которую дал он сам («MacBook»), и когда добавлен.</summary>
public sealed record UserPasskeyResponse(string? Label, DateTimeOffset CreatedAt);

/// <summary>Набор кодов восстановления: когда создан, сколько неиспользованных осталось из скольких выдано (null — Keycloak не сообщил). Самих кодов у сервиса нет.</summary>
public sealed record UserRecoveryCodesResponse(DateTimeOffset CreatedAt, int? Remaining, int? Total);
