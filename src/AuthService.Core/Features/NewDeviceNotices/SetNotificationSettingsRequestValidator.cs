using AuthService.Contracts.Me;
using FluentValidation;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.NewDeviceNotices;

/// <summary>newDevice обязателен: true или false.</summary>
public sealed class SetNotificationSettingsRequestValidator : AbstractValidator<SetNotificationSettingsRequest>
{
    public SetNotificationSettingsRequestValidator() =>
        RuleFor(request => request.NewDevice)
            .NotNull()
            .WithError(GeneralErrors.ValueIsRequired("newDevice"));
}
