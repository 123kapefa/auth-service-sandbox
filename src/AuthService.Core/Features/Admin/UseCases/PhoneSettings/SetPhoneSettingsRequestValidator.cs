using AuthService.Contracts.Admin;
using AuthService.Core.Features.Admin.UseCases.UserPhone;
using FluentValidation;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.PhoneSettings;

/// <summary>Страна по умолчанию обязательна и должна быть из таблицы стран (ISO, как в PhoneCountries). Ту же проверку делает плагин Keycloak.</summary>
public sealed class SetPhoneSettingsRequestValidator : AbstractValidator<SetPhoneSettingsRequest>
{
    public SetPhoneSettingsRequestValidator()
    {
        RuleFor(request => request.DefaultCountry)
            .Cascade(CascadeMode.Stop)
            .Must(country => !string.IsNullOrWhiteSpace(country))
            .WithError(GeneralErrors.ValueIsRequired("defaultCountry"))
            .Must(PhoneCountries.IsKnown)
            .WithError(GeneralErrors.ValueIsInvalid("defaultCountry"));
    }
}
