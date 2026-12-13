using System.Net.Mail;
using AuthService.Contracts.Admin;
using AuthService.Domain.Invitations;
using FluentValidation;
using Microsoft.Extensions.Options;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Invitations;

/// <summary>
/// Канал — email или phone; адрес подходит каналу (почта или номер 10–15 цифр); роли — от 1 до 20 непустых имён; срок — от 1 дня до предела из
/// настройки. Есть ли такие роли в приложении и хватает ли прав у приглашающего — решает хендлер.
/// </summary>
public sealed class CreateInvitationRequestValidator : AbstractValidator<CreateInvitationRequest>
{
    public const int MIN_PHONE_DIGITS = 10;
    public const int MAX_PHONE_DIGITS = 15;

    public CreateInvitationRequestValidator(IOptions<InvitationOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);

        RuleFor(request => request.Channel)
            .NotEmpty()
            .WithError(GeneralErrors.ValueIsRequired("channel"));
        RuleFor(request => request.Channel)
            .Must(channel => TryParseChannel(channel, out _))
            .When(request => !string.IsNullOrEmpty(request.Channel))
            .WithError(GeneralErrors.ValueIsInvalid("channel"));

        RuleFor(request => request.Address)
            .NotEmpty()
            .WithError(GeneralErrors.ValueIsRequired("address"));
        RuleFor(request => request.Address)
            .MaximumLength(Invitation.MAX_ADDRESS_LENGTH)
            .WithError(GeneralErrors.LengthIsInvalid("address", max: Invitation.MAX_ADDRESS_LENGTH));
        RuleFor(request => request)
            .Must(request => IsAddress(request.Channel, request.Address))
            .When(request => TryParseChannel(request.Channel, out _) && !string.IsNullOrWhiteSpace(request.Address) && request.Address.Length <= Invitation.MAX_ADDRESS_LENGTH)
            .WithError(GeneralErrors.InvalidFormat("address"));

        RuleFor(request => request.Roles)
            .NotEmpty()
            .WithError(GeneralErrors.ValueIsRequired("roles"));
        RuleFor(request => request.Roles)
            .Must(roles => roles!.Count <= Invitation.MAX_ROLES)
            .When(request => request.Roles is not null)
            .WithError(GeneralErrors.OutOfRange("roles", max: Invitation.MAX_ROLES));
        RuleForEach(request => request.Roles)
            .Must(role => !string.IsNullOrWhiteSpace(role) && role.Length <= Invitation.MAX_ROLE_LENGTH)
            .WithError(GeneralErrors.ValueIsInvalid("roles"));

        RuleFor(request => request.ExpiresInDays)
            .InclusiveBetween(1, options.Value.MaxDays)
            .When(request => request.ExpiresInDays is not null)
            .WithError(GeneralErrors.OutOfRange("expiresInDays", min: 1, max: options.Value.MaxDays));
    }

    /// <summary>email или phone без учёта регистра.</summary>
    public static bool TryParseChannel(string? value, out InvitationChannel channel)
    {
        channel = InvitationChannel.Email;
        if (string.Equals(value, "email", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(value, "phone", StringComparison.OrdinalIgnoreCase))
        {
            channel = InvitationChannel.Phone;
            return true;
        }

        return false;
    }

    internal static bool IsAddress(string? channel, string? address)
    {
        if (!TryParseChannel(channel, out InvitationChannel parsed) || string.IsNullOrWhiteSpace(address))
        {
            return false;
        }

        if (parsed == InvitationChannel.Phone)
        {
            int digits = Invitation.NormalizeAddress(parsed, address).Length;
            return digits is >= MIN_PHONE_DIGITS and <= MAX_PHONE_DIGITS
                && address.All(character => char.IsAsciiDigit(character) || character is '+' or ' ' or '-' or '(' or ')');
        }

        string email = address.Trim();
        return MailAddress.TryCreate(email, out MailAddress? mail) && string.Equals(mail.Address, email, StringComparison.Ordinal) && email.Contains('.', StringComparison.Ordinal);
    }
}
