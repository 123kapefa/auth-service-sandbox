using AuthService.Contracts.Services;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Auth.Cookies;
using AuthService.Core.Features.Auth.ReturnUrls;
using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.Core.Features.Auth.UseCases.Login;

/// <summary>Результат начала входа: куда отправить браузер и что запомнить до его возврата.</summary>
public sealed record LoginStart(Uri RedirectTo, LoginState State);

/// <summary>
/// Начало входа: адрес страницы входа с PKCE и проверенный return_to; action — действие с учётной записью.
/// level (recent, second-factor) — подтверждение действия (step-up, ADR 0031): вход заново (prompt=login). Для second-factor
/// у человека должен быть второй фактор (приложение-аутентификатор, коды восстановления или ключ доступа): иначе повторный
/// вход не даст того, чего требует приложение, и человек ходил бы по кругу — вместо этого ответ 409 «настройте второй фактор»
/// (у человека без открытой сессии сервис фактора не видит: проверка пропускается, а вход сам по себе безопасен).
/// </summary>
public sealed class LoginHandler(IIdentityProvider identityProvider, ReturnUrlValidator returnUrls, IIdentityAdmin identityAdmin)
{
    public async Task<Result<LoginStart, Error>> Handle(
        string? returnTo,
        bool reauthenticate,
        string? action,
        string? credential,
        string? app,
        Uri callbackUrl,
        CancellationToken cancellationToken,
        string? level = null,
        Guid? currentUserId = null)
    {
        if (!string.IsNullOrEmpty(level))
        {
            if (!StepUpLevels.IsValid(level) || string.Equals(level, StepUpLevels.NONE, StringComparison.Ordinal))
            {
                return AuthErrors.UnknownStepUpLevel(level);
            }

            reauthenticate = true; // подтверждение — всегда вход заново
            if (string.Equals(level, StepUpLevels.SECOND_FACTOR, StringComparison.Ordinal) && currentUserId is { } userId)
            {
                Result<IReadOnlyList<string>, Error> types = await identityAdmin.GetCredentialTypesAsync(userId, cancellationToken);
                if (types.IsFailure)
                {
                    return types.Error;
                }

                if (!types.Value.Any(type => Credentials.TwoFactor.Contains(type, StringComparer.Ordinal)
                                             || string.Equals(type, Credentials.PASSKEY, StringComparison.Ordinal)))
                {
                    return AuthErrors.SecondFactorNotConfigured();
                }
            }
        }

        AccountActionRequest? accountAction = null;
        if (!string.IsNullOrEmpty(action))
        {
            if (!AccountActions.TryParse(action, out AccountAction parsed))
            {
                return AuthErrors.UnknownAccountAction(action);
            }

            // Удалить — что именно: Id учётных данных строго в виде GUID (xxxxxxxx-xxxx-…), иначе в kc_action попал бы
            // произвольный текст; дальше уходит его каноническая запись.
            Guid credentialId = Guid.Empty;
            if (parsed == AccountAction.DeleteCredential && !Guid.TryParseExact(credential, "D", out credentialId))
            {
                return AuthErrors.CredentialRequired();
            }

            accountAction = new AccountActionRequest(
                parsed,
                parsed == AccountAction.DeleteCredential ? credentialId.ToString("D") : null);
        }

        Result<AuthorizationRequest, Error> request =
            await identityProvider.CreateAuthorizationRequestAsync(callbackUrl, reauthenticate, accountAction, BrandingApps.Normalize(app), cancellationToken);
        if (request.IsFailure)
        {
            return request.Error;
        }

        return new LoginStart(
            request.Value.Url,
            new LoginState(request.Value.State, request.Value.CodeVerifier, returnUrls.Resolve(returnTo), accountAction is null ? null : action));
    }
}
