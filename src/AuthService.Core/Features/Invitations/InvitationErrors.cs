using SharedKernel;

namespace AuthService.Core.Features.Invitations;

public static class InvitationErrors
{
    /// <summary>Нет такого приглашения (или токен чужой, неверный).</summary>
    public static Error NotFound() =>
        Error.NotFound("invitation.not_found", "Приглашение не найдено. Проверьте ссылку или попросите прислать новую.");

    public static Error Expired() =>
        Error.Conflict("invitation.expired", "Срок приглашения истёк. Попросите прислать новое.");

    public static Error Revoked() =>
        Error.Conflict("invitation.revoked", "Приглашение отозвано. Попросите прислать новое.");

    public static Error AlreadyUsed() =>
        Error.Conflict("invitation.already_used", "Приглашение уже принято.");

    /// <summary>Вошёл человек с другим подтверждённым адресом: приглашение остаётся ожидать нужного.</summary>
    public static Error AddressMismatch() =>
        Error.Authorization(
            "invitation.address_mismatch",
            "Приглашение отправлено на другой адрес. Войдите с тем номером или почтой, на которые оно пришло, и подтвердите их.");

    /// <summary>У приглашённого нет подтверждённого адреса нужного вида.</summary>
    public static Error AddressNotConfirmed() =>
        Error.Authorization(
            "invitation.address_not_confirmed",
            "Адрес приглашения не подтверждён в вашей учётной записи. Войдите по коду на этот номер или почту.");

    /// <summary>На этот адрес в приложении уже есть ожидающее приглашение: повторное создание не нужно — отправьте его заново.</summary>
    public static Error AlreadyPending() =>
        Error.Conflict("invitation.already_pending", "Этому адресу уже отправлено приглашение в это приложение. Отправьте его заново или отзовите.");

    /// <summary>Отозвать и отправить заново можно только то, что ещё не принято и не отозвано.</summary>
    public static Error NotPending() =>
        Error.Conflict("invitation.not_pending", "Приглашение уже принято или отозвано.");

    public static Error Blocked() =>
        Error.Authorization("invitation.user_blocked", "Учётная запись заблокирована.");
}
