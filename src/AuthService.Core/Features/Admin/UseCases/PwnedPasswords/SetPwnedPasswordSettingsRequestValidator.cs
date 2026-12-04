using AuthService.Contracts.Admin;
using FluentValidation;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.PwnedPasswords;

/// <summary>Включено или выключено должно быть задано.</summary>
public sealed class SetPwnedPasswordSettingsRequestValidator : AbstractValidator<SetPwnedPasswordSettingsRequest>
{
    public SetPwnedPasswordSettingsRequestValidator()
    {
        RuleFor(request => request.Enabled)
            .NotNull()
            .WithError(GeneralErrors.ValueIsRequired("enabled"));
    }
}
