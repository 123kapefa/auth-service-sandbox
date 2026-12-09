using System.Text.RegularExpressions;
using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using FluentValidation;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.ExternalLogin;

/// <summary>
/// Внешний вход: пустое поле — «не менять», поэтому проверяется только заполненное; секрет из одних пробелов — не «пусто», а ошибка формата. Client ID — латиница, цифры, точка, дефис, подчёркивание (до 100 знаков); секрет — печатные знаки ASCII
/// без пробелов (16–200), без «${» (ссылка на хранилище секретов Keycloak). Ошибки не повторяют значение: секрет не должен попасть в ответ или журнал.
/// </summary>
public sealed partial class SaveExternalLoginRequestValidator : AbstractValidator<SaveExternalLoginRequest>
{
    public SaveExternalLoginRequestValidator()
    {
        RuleFor(request => request.ClientId)
            .Must(id => string.IsNullOrWhiteSpace(id) || id.Trim().Length <= ExternalLoginRules.CLIENT_ID_MAX_LENGTH)
            .WithError(GeneralErrors.LengthIsInvalid("clientId", max: ExternalLoginRules.CLIENT_ID_MAX_LENGTH));
        RuleFor(request => request.ClientId)
            .Must(id => string.IsNullOrWhiteSpace(id) || ClientIdPattern().IsMatch(id.Trim()))
            .WithError(GeneralErrors.InvalidFormat("clientId"));
        RuleFor(request => request.ClientSecret)
            .Must(secret => string.IsNullOrEmpty(secret)
                || (secret.Length >= ExternalLoginRules.SECRET_MIN_LENGTH && secret.Length <= ExternalLoginRules.SECRET_MAX_LENGTH))
            .WithError(GeneralErrors.LengthIsInvalid("clientSecret", ExternalLoginRules.SECRET_MIN_LENGTH, ExternalLoginRules.SECRET_MAX_LENGTH));
        RuleFor(request => request.ClientSecret)
            .Must(secret => string.IsNullOrEmpty(secret) || (SecretPattern().IsMatch(secret) && !secret.Contains("${", StringComparison.Ordinal)))
            .WithError(GeneralErrors.InvalidFormat("clientSecret"));
    }

    [GeneratedRegex(ExternalLoginRules.CLIENT_ID_PATTERN, RegexOptions.CultureInvariant)]
    private static partial Regex ClientIdPattern();

    [GeneratedRegex(ExternalLoginRules.SECRET_PATTERN, RegexOptions.CultureInvariant)]
    private static partial Regex SecretPattern();
}
