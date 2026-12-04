using AuthService.Contracts.Admin;
using FluentValidation;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.UserPhone;

/// <summary>
/// Номер обязателен, не длиннее 32 символов (запас на пробелы, скобки и дефисы) и должен быть настоящим номером (10–15 цифр, как у плагина входа; у стран из таблицы — ещё и длина национальной части по стране);
/// занят ли и не тот же ли — решает хендлер.
/// </summary>
public sealed class ChangePhoneRequestValidator : AbstractValidator<ChangePhoneRequest>
{
    public const int MAX_INPUT_LENGTH = 32;

    public ChangePhoneRequestValidator()
    {
        RuleFor(request => request.Phone)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .WithError(GeneralErrors.ValueIsRequired("phone"))
            .MaximumLength(MAX_INPUT_LENGTH)
            .WithError(GeneralErrors.LengthIsInvalid("phone", max: MAX_INPUT_LENGTH))
            .Must(phone => PhoneNumbers.TryToLogin(phone, out string login) && PhoneCountries.LengthFits(login))
            .WithError(GeneralErrors.InvalidFormat("phone"));
    }
}
