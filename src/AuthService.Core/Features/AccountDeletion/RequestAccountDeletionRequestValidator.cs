using AuthService.Contracts.Me;
using FluentValidation;
using Validation;

namespace AuthService.Core.Features.AccountDeletion;

/// <summary>Человек подтвердил удаление явно: confirmed равно true.</summary>
public sealed class RequestAccountDeletionRequestValidator : AbstractValidator<RequestAccountDeletionRequest>
{
    public RequestAccountDeletionRequestValidator() =>
        RuleFor(request => request.Confirmed)
            .Must(confirmed => confirmed == true)
            .WithError(AccountDeletionErrors.ConfirmationRequired());
}
