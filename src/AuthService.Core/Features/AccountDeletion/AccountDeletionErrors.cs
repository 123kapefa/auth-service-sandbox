using SharedKernel;

namespace AuthService.Core.Features.AccountDeletion;

public static class AccountDeletionErrors
{
    /// <summary>Человек единственный админ приложений: сначала нужно передать права.</summary>
    public static Error LastAdmin(IReadOnlyList<string> apps)
    {
        ArgumentNullException.ThrowIfNull(apps);
        return Error.Conflict(
            "account_deletion.last_admin",
            $"Вы единственный администратор {(apps.Count == 1 ? "приложения" : "приложений")}: {string.Join(", ", apps)}. "
            + "Передайте права администратора другому человеку и повторите запрос.");
    }

    /// <summary>Не подтвердил: без явного подтверждения запрос не принимается.</summary>
    public static Error ConfirmationRequired() =>
        Error.Validation("account_deletion.confirmation_required", "Подтвердите удаление аккаунта.", "confirmed");

    /// <summary>Срок вышел и аккаунт уже удаляется: отменить поздно.</summary>
    public static Error InProgress() =>
        Error.Conflict("account_deletion.in_progress", "Срок вышел, аккаунт уже удаляется: отменить нельзя.");
}
