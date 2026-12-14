using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Installation;
using AuthService.Core.Features.Invitations;
using AuthService.Domain.Invitations;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Colleagues;

/// <summary>
/// Рабочий аккаунт приглашаемого коллеги (19.6, ADR 0039), только на экземпляре входа сотрудников. Проект приглашает коллегу и узким ключом просит staff завести ему аккаунт:
/// без пароля, без прав и без подтверждённого адреса — войти в него можно только кодом на этот адрес (так владелец доказывает адрес, плагин отмечает почту подтверждённой),
/// затем вход заставит настроить второй фактор. Незнакомый адрес аккаунта по коду не получает (регистрации в staff нет), поэтому без этого шага приглашённому некуда входить.
/// Аккаунт для адреса уже есть — ничего не меняется: коллега принимает приглашение им.
/// </summary>
public sealed partial class ColleagueAccountsHandler(
    IIdentityAdmin identityAdmin,
    IOptions<InstallationOptions> installation,
    ILogger<ColleagueAccountsHandler> logger)
{
    public async Task<Result<ColleagueAccountResponse, Error>> HandleAsync(ColleagueAccountRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!installation.Value.IsStaff)
        {
            return Error.NotFound("colleagues.not_found", "Адрес не найден.");
        }

        if (!CreateInvitationRequestValidator.TryParseChannel(request.Channel, out InvitationChannel channel))
        {
            return GeneralErrors.ValueIsInvalid("channel");
        }

        if (!CreateInvitationRequestValidator.IsAddress(request.Channel, request.Address))
        {
            return GeneralErrors.InvalidFormat("address");
        }

        string address = Invitation.NormalizeAddress(channel, request.Address!);
        NewUser user = channel == InvitationChannel.Email
            ? new NewUser(address, address, false, new Dictionary<string, string>(StringComparer.Ordinal))
            : new NewUser(address, null, false, new Dictionary<string, string>(StringComparer.Ordinal) { ["phone"] = "+" + address });

        Result<Guid, Error> created = await identityAdmin.CreateUserAsync(user, cancellationToken);
        if (created.IsSuccess)
        {
            LogCreated(logger, created.Value);
            return new ColleagueAccountResponse(true);
        }

        return created.Error.Type == ErrorType.CONFLICT ? new ColleagueAccountResponse(false) : created.Error;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Рабочий аккаунт приглашаемого коллеги создан: {UserId}.")]
    private static partial void LogCreated(ILogger logger, Guid userId);
}
