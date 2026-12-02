using AuthService.Contracts.Admin;
using FluentValidation;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.UserPhone;

/// <summary>Номер обязателен и должен быть настоящим номером (10–15 цифр, как у плагина входа); занят ли и не тот же ли — решает хендлер.</summary>
public sealed class ChangePhoneRequestValidator : AbstractValidator<ChangePhoneRequest>
{
    public ChangePhoneRequestValidator()
    {
        RuleFor(request => request.Phone)
            .NotEmpty()
            .WithError(GeneralErrors.ValueIsRequired("phone"));
        RuleFor(request => request.Phone)
            .Must(phone => PhoneNumbers.TryToLogin(phone, out _))
            .When(request => !string.IsNullOrWhiteSpace(request.Phone))
            .WithError(GeneralErrors.InvalidFormat("phone"));
    }
}
