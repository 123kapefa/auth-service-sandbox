using System.Net.Mail;
using AuthService.Contracts.Auth;
using AuthService.Core.Features.Admin.UseCases.UserPhone;
using FluentValidation;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.FirstSetup;

/// <summary>
/// Запрос первичной настройки: код обязателен; почта — настоящий адрес; телефон, если указан, — настоящий номер (10–15 цифр); пароль — от 12 до 128 знаков.
/// Остальные требования к паролю (утёкший, простой) решает политика проекта в Keycloak.
/// </summary>
public sealed class FirstSetupRequestValidator : AbstractValidator<FirstSetupRequest>
{
    public const int MIN_PASSWORD_LENGTH = 12;
    public const int MAX_PASSWORD_LENGTH = 128;
    public const int MAX_EMAIL_LENGTH = 255;
    public const int MAX_CODE_LENGTH = 64;

    public FirstSetupRequestValidator()
    {
        RuleFor(request => request.Code)
            .NotEmpty()
            .WithError(GeneralErrors.ValueIsRequired("code"));
        RuleFor(request => request.Code)
            .MaximumLength(MAX_CODE_LENGTH)
            .WithError(GeneralErrors.LengthIsInvalid("code", max: MAX_CODE_LENGTH));

        RuleFor(request => request.Email)
            .NotEmpty()
            .WithError(GeneralErrors.ValueIsRequired("email"));
        RuleFor(request => request.Email)
            .MaximumLength(MAX_EMAIL_LENGTH)
            .WithError(GeneralErrors.LengthIsInvalid("email", max: MAX_EMAIL_LENGTH));
        RuleFor(request => request.Email)
            .Must(email => IsEmail(email!.Trim()))
            .When(request => !string.IsNullOrWhiteSpace(request.Email) && request.Email.Length <= MAX_EMAIL_LENGTH)
            .WithError(GeneralErrors.InvalidFormat("email"));

        RuleFor(request => request.Phone)
            .Must(phone => PhoneNumbers.TryToLogin(phone, out _))
            .When(request => !string.IsNullOrWhiteSpace(request.Phone))
            .WithError(GeneralErrors.InvalidFormat("phone"));

        RuleFor(request => request.Password)
            .NotEmpty()
            .WithError(GeneralErrors.ValueIsRequired("password"));
        RuleFor(request => request.Password)
            .Must(password => password!.Length is >= MIN_PASSWORD_LENGTH and <= MAX_PASSWORD_LENGTH)
            .When(request => !string.IsNullOrEmpty(request.Password))
            .WithError(GeneralErrors.LengthIsInvalid("password", min: MIN_PASSWORD_LENGTH, max: MAX_PASSWORD_LENGTH));
    }

    /// <summary>Адрес вида имя@домен.зона, без имени отправителя и пробелов.</summary>
    public static bool IsEmail(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsWhiteSpace))
        {
            return false;
        }

        return MailAddress.TryCreate(value, out MailAddress? address)
            && string.Equals(address.Address, value, StringComparison.Ordinal)
            && address.Host.Contains('.', StringComparison.Ordinal);
    }
}
