namespace AuthService.Contracts.Auth;

/// <summary>
/// Первичная настройка (16.1.1, ADR 0035): создать первого админа проекта. Только пока в проекте нет админа и только с одноразовым кодом из журнала сервера.
/// </summary>
/// <param name="Code">Одноразовый код из журнала сервиса (регистр, дефисы и пробелы не важны).</param>
/// <param name="Email">Почта админа (обязательна): код входа и письма придут на неё; логин, если телефона нет.</param>
/// <param name="Phone">Телефон админа (по желанию); если указан — он логин.</param>
/// <param name="Password">Пароль, не короче 12 символов; проверяется политикой проекта (в том числе базами утечек).</param>
/// <param name="ProtectOwner">Защитить владельца: другие админы не смогут его удалить, заблокировать и лишить роли. По умолчанию — да.</param>
public sealed record FirstSetupRequest(string? Code, string? Email, string? Phone, string? Password, bool? ProtectOwner);

/// <summary>Первый админ создан: войти можно обычным экраном входа, второй фактор настроить при первом входе.</summary>
/// <param name="UserId">Id созданного админа.</param>
/// <param name="Login">Логин для входа: номер цифрами или почта.</param>
/// <param name="OwnerProtected">Владелец защищён.</param>
public sealed record FirstSetupResponse(Guid UserId, string Login, bool OwnerProtected);

/// <summary>GET /auth/first-setup: настройка открыта (иначе 404, причина не раскрывается).</summary>
/// <param name="Open">Всегда true: закрытая настройка отвечает 404.</param>
/// <param name="Staff">true — это вход сотрудников: создаётся главный админ, защиты владельца нет (её заменяет отметка главного админа).</param>
public sealed record FirstSetupStateResponse(bool Open, bool Staff = false);
