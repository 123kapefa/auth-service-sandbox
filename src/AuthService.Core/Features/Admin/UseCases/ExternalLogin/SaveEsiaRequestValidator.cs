using System.Text.RegularExpressions;
using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using FluentValidation;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.ExternalLogin;

/// <summary>
/// Госуслуги: пустое поле — «не менять», поэтому проверяется только заполненное. Мнемоника — как Client ID; хэш сертификата — 64 или 128 шестнадцатеричных знаков; среда — test или prod; токен сервиса
/// подписи — 16–500 печатных знаков ASCII без пробелов и без «${». Адрес сервиса подписи здесь проверяется по форме (абсолютный http(s), до 300 знаков): политику адреса (не localhost, не служебные
/// адреса, http только во внутренней сети) применяет плагин Keycloak, на его стороне она и разрешает имена. Ошибки не повторяют значение: токен не должен попасть в ответ или журнал.
/// </summary>
public sealed partial class SaveEsiaRequestValidator : AbstractValidator<SaveEsiaRequest>
{
    public SaveEsiaRequestValidator()
    {
        RuleFor(request => request.ClientId)
            .Must(id => string.IsNullOrWhiteSpace(id) || id.Trim().Length <= ExternalLoginRules.CLIENT_ID_MAX_LENGTH)
            .WithError(GeneralErrors.LengthIsInvalid("clientId", max: ExternalLoginRules.CLIENT_ID_MAX_LENGTH));
        RuleFor(request => request.ClientId)
            .Must(id => string.IsNullOrWhiteSpace(id) || ClientIdPattern().IsMatch(id.Trim()))
            .WithError(GeneralErrors.InvalidFormat("clientId"));
        RuleFor(request => request.SignerUrl)
            .Must(url => string.IsNullOrWhiteSpace(url) || url.Trim().Length <= ExternalLoginRules.SIGNER_URL_MAX_LENGTH)
            .WithError(GeneralErrors.LengthIsInvalid("signerUrl", max: ExternalLoginRules.SIGNER_URL_MAX_LENGTH));
        RuleFor(request => request.SignerUrl)
            .Must(url => string.IsNullOrWhiteSpace(url) || IsHttpUrl(url.Trim()))
            .WithError(GeneralErrors.InvalidFormat("signerUrl"));
        RuleFor(request => request.SignerToken)
            .Must(token => string.IsNullOrEmpty(token) || (token.Length >= ExternalLoginRules.SIGNER_TOKEN_MIN_LENGTH && token.Length <= ExternalLoginRules.SIGNER_TOKEN_MAX_LENGTH))
            .WithError(GeneralErrors.LengthIsInvalid("signerToken", ExternalLoginRules.SIGNER_TOKEN_MIN_LENGTH, ExternalLoginRules.SIGNER_TOKEN_MAX_LENGTH));
        RuleFor(request => request.SignerToken)
            .Must(token => string.IsNullOrEmpty(token) || (SecretPattern().IsMatch(token) && !token.Contains("${", StringComparison.Ordinal)))
            .WithError(GeneralErrors.InvalidFormat("signerToken"));
        RuleFor(request => request)
            .Must(request => string.IsNullOrEmpty(request.SignerToken) || request.RemoveSignerToken != true)
            .WithError(GeneralErrors.InvalidFormat("removeSignerToken"));
        RuleFor(request => request.CertificateHash)
            .Must(hash => string.IsNullOrWhiteSpace(hash) || CertificateHashPattern().IsMatch(hash.Trim()))
            .WithError(GeneralErrors.InvalidFormat("certificateHash"));
        RuleFor(request => request.Environment)
            .Must(environment => string.IsNullOrWhiteSpace(environment) || environment.Trim().ToUpperInvariant() is "TEST" or "PROD")
            .WithError(GeneralErrors.InvalidFormat("environment"));
    }

    /// <summary>
    /// Адрес — не место для секретов: ни логина с паролем, ни параметров, ни фрагмента (адрес показывается админам и пишется в журнал; токен — отдельное поле, только на запись).
    /// </summary>
    private static bool IsHttpUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.Host)
        && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);

    [GeneratedRegex(ExternalLoginRules.CLIENT_ID_PATTERN, RegexOptions.CultureInvariant)]
    private static partial Regex ClientIdPattern();

    [GeneratedRegex(ExternalLoginRules.SECRET_PATTERN, RegexOptions.CultureInvariant)]
    private static partial Regex SecretPattern();

    [GeneratedRegex(ExternalLoginRules.CERTIFICATE_HASH_PATTERN, RegexOptions.CultureInvariant)]
    private static partial Regex CertificateHashPattern();
}
