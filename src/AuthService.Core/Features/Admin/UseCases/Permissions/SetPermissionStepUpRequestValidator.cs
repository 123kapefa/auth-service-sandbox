using AuthService.Contracts.Admin;
using AuthService.Contracts.Services;
using FluentValidation;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.Permissions;

/// <summary>Уровень подтверждения — none, recent или second-factor (17.5).</summary>
public sealed class SetPermissionStepUpRequestValidator : AbstractValidator<SetPermissionStepUpRequest>
{
    public SetPermissionStepUpRequestValidator()
    {
        RuleFor(request => request.Level)
            .NotEmpty()
            .WithError(GeneralErrors.ValueIsRequired("level"));
        RuleFor(request => request.Level)
            .Must(StepUpLevels.IsValid)
            .When(request => !string.IsNullOrEmpty(request.Level))
            .WithError(GeneralErrors.ValueIsInvalid("level"));
    }
}
