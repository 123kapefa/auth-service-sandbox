using AuthService.Contracts.Admin;
using FluentValidation;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.SecondFactorSettings;

/// <summary>Включено задано (true или false).</summary>
public sealed class SetSecondFactorSettingsRequestValidator : AbstractValidator<SetSecondFactorSettingsRequest>
{
    public SetSecondFactorSettingsRequestValidator()
    {
        RuleFor(request => request.Enabled)
            .NotNull()
            .WithError(GeneralErrors.ValueIsRequired("enabled"));
    }
}
