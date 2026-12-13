namespace AuthService.Contracts.Admin;

/// <summary>POST /auth/services/colleague-accounts (вход сотрудников, ключ проекта): завести рабочий аккаунт приглашаемого коллеги.</summary>
/// <param name="Channel">email или phone.</param>
/// <param name="Address">Почта или номер приглашаемого.</param>
public sealed record ColleagueAccountRequest(string? Channel, string? Address);

/// <summary>Рабочий аккаунт для адреса есть. <c>Created</c> — создан сейчас; false — такой аккаунт уже был (принимает приглашение им).</summary>
public sealed record ColleagueAccountResponse(bool Created);
