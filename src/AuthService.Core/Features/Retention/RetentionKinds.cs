namespace AuthService.Core.Features.Retention;

/// <summary>Виды данных очистки: значение метки <c>kind</c> метрики и ключ в таблице политики. Без персональных данных.</summary>
public static class RetentionKinds
{
    public const string AUDIT = "audit";
    public const string LOGIN_DEVICES = "login_devices";
    public const string INVITATIONS = "invitations";
    public const string ACCOUNT_DELETIONS = "account_deletions";

    /// <summary>Виды, которые чистит сама очистка (Retention), — по порядку.</summary>
    public static IReadOnlyList<string> Cleaned { get; } = [AUDIT, LOGIN_DEVICES, INVITATIONS, ACCOUNT_DELETIONS];
}
