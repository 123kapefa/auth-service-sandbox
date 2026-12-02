namespace AuthService.Contracts.Admin;

/// <summary>
/// PUT /auth/admin/users/{id}/phone — сменить номер телефона за человека (16.2). Phone — новый номер в любом привычном виде (+7 999 000-00-02, 89990000002):
/// сервис приведёт его к E.164 по тем же правилам, что и вход по коду.
/// </summary>
public sealed record ChangePhoneRequest(string? Phone);
