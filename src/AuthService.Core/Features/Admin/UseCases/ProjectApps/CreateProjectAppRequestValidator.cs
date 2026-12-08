using System.Text.RegularExpressions;
using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using FluentValidation;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.ProjectApps;

/// <summary>
/// Приложение: код — строчная латиница, цифры и дефис (2–40 знаков, с буквы), название до 100 знаков, роль по умолчанию до 63, адресов не больше 5.
/// Зарезервированные коды и опасные адреса отсекает плагин Keycloak (AppRules): его ответ приходит той же ошибкой проверки.
/// </summary>
public sealed partial class CreateProjectAppRequestValidator : AbstractValidator<CreateProjectAppRequest>
{
    public CreateProjectAppRequestValidator()
    {
        RuleFor(request => request.Code)
            .Must(code => !string.IsNullOrWhiteSpace(code))
            .WithError(GeneralErrors.ValueIsRequired("code"));
        RuleFor(request => request.Code)
            .Must(code => string.IsNullOrWhiteSpace(code) || CodePattern().IsMatch(code))
            .WithError(GeneralErrors.InvalidFormat("code"));
        RuleFor(request => request.Name)
            .Must(name => !string.IsNullOrWhiteSpace(name))
            .WithError(GeneralErrors.ValueIsRequired("name"));
        RuleFor(request => request.Name)
            .Must(name => name is null || name.Trim().Length <= ProjectAppRules.NAME_MAX_LENGTH)
            .WithError(GeneralErrors.LengthIsInvalid("name", max: ProjectAppRules.NAME_MAX_LENGTH));
        RuleFor(request => request.DefaultRole)
            .Must(role => role is null || role.Trim().Length <= ProjectAppRules.ROLE_MAX_LENGTH)
            .WithError(GeneralErrors.LengthIsInvalid("defaultRole", max: ProjectAppRules.ROLE_MAX_LENGTH));
        RuleFor(request => request.WebUrls)
            .Must(urls => WebUrlsRules.IsCountValid(urls))
            .WithError(WebUrlsRules.TooMany);
        RuleFor(request => request.WebUrls)
            .Must(urls => WebUrlsRules.IsLengthValid(urls))
            .WithError(GeneralErrors.LengthIsInvalid("webUrls", max: ProjectAppRules.WEB_URL_MAX_LENGTH));
    }

    [GeneratedRegex(ProjectAppRules.CODE_PATTERN, RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
