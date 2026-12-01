using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using FluentValidation;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.Consent;

/// <summary>
/// Включено задано; версия до 64 символов, ссылка — https до 2000, текст до 2000. Если согласие включено — версия и
/// ссылка обязательны. Те же правила проверяет плагин Keycloak.
/// </summary>
public sealed class SetConsentSettingsRequestValidator : AbstractValidator<SetConsentSettingsRequest>
{
    public SetConsentSettingsRequestValidator()
    {
        RuleFor(request => request.Enabled)
            .NotNull()
            .WithError(GeneralErrors.ValueIsRequired("enabled"));

        RuleFor(request => request.Version)
            .Must(version => !string.IsNullOrWhiteSpace(version))
            .When(request => request.Enabled == true)
            .WithError(GeneralErrors.ValueIsRequired("version"));
        RuleFor(request => request.Version)
            .Must(version => version is null || version.Length <= ConsentRules.VERSION_MAX)
            .WithError(GeneralErrors.LengthIsInvalid("version", 0, ConsentRules.VERSION_MAX));

        RuleFor(request => request.Url)
            .Must(url => !string.IsNullOrWhiteSpace(url))
            .When(request => request.Enabled == true)
            .WithError(GeneralErrors.ValueIsRequired("url"));
        RuleFor(request => request.Url)
            .Must(url => string.IsNullOrWhiteSpace(url) || IsHttps(url))
            .WithError(GeneralErrors.InvalidFormat("url"));
        RuleFor(request => request.Url)
            .Must(url => url is null || url.Length <= ConsentRules.URL_MAX)
            .WithError(GeneralErrors.LengthIsInvalid("url", 0, ConsentRules.URL_MAX));

        RuleFor(request => request.Text)
            .Must(text => text is null || text.Length <= ConsentRules.TEXT_MAX)
            .WithError(GeneralErrors.LengthIsInvalid("text", 0, ConsentRules.TEXT_MAX));
    }

    private static bool IsHttps(string url) =>
        !url.Any(char.IsWhiteSpace) && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal) && !string.IsNullOrEmpty(uri.Host);
}
