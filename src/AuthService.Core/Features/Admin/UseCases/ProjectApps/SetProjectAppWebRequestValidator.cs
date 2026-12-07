using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using FluentValidation;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.ProjectApps;

/// <summary>Адреса возврата: хотя бы один (как у плагина: приложение без адреса не войдёт), не больше 5, каждый до 200 знаков. Схему, хост и опасные адреса проверяет плагин Keycloak.</summary>
public sealed class SetProjectAppWebRequestValidator : AbstractValidator<SetProjectAppWebRequest>
{
    public SetProjectAppWebRequestValidator()
    {
        RuleFor(request => request.WebUrls)
            .Must(urls => urls is not null && urls.Any(url => !string.IsNullOrWhiteSpace(url)))
            .WithError(GeneralErrors.ValueIsRequired("webUrls"));
        RuleFor(request => request.WebUrls)
            .Must(urls => WebUrlsRules.IsCountValid(urls))
            .WithError(WebUrlsRules.TooMany);
        RuleFor(request => request.WebUrls)
            .Must(urls => WebUrlsRules.IsLengthValid(urls))
            .WithError(GeneralErrors.LengthIsInvalid("webUrls", max: ProjectAppRules.WEB_URL_MAX_LENGTH));
    }
}

internal static class WebUrlsRules
{
    internal static Error TooMany { get; } =
        Error.Validation("projectApps.too_many_urls", $"Адресов возврата — не больше {ProjectAppRules.WEB_URLS_MAX}.", "webUrls");

    internal static bool IsCountValid(IReadOnlyList<string>? urls) => urls is null || urls.Count <= ProjectAppRules.WEB_URLS_MAX;

    internal static bool IsLengthValid(IReadOnlyList<string>? urls) =>
        urls is null || urls.All(url => url is not null && url.Length <= ProjectAppRules.WEB_URL_MAX_LENGTH);
}
