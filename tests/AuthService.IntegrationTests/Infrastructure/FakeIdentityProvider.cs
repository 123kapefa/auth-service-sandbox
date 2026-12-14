using System.Collections.ObjectModel;
using AuthService.Core.Abstractions;
using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>Подставной сервер входа: отвечает так, как задал тест, и запоминает, что у него спрашивали.</summary>
public sealed class FakeIdentityProvider : IIdentityProvider
{
    public static readonly DateTimeOffset AccessExpires = DateTimeOffset.UtcNow.AddMinutes(15);

    public AuthorizationRequest? LastAuthorization { get; private set; }

    public Collection<(string Code, string CodeVerifier, Uri RedirectUri)> Exchanges { get; } = [];

    public Collection<string> Refreshes { get; } = [];

    public Collection<string> Logouts { get; } = [];

    public Result<TokenSet, Error> TokenResult { get; set; } = Tokens("access-1", "refresh-1");

    public UnitResult<Error> LogoutResult { get; set; } = UnitResult.Success<Error>();

    /// <summary>Ответ на проверку logout_token: по умолчанию — недействителен.</summary>
    public Result<LogoutNotice, Error> LogoutNoticeResult { get; set; } = IdentityProviderErrors.LogoutTokenInvalid();

    public static TokenSet Tokens(string access, string refresh) =>
        new(access, AccessExpires, refresh, DateTimeOffset.UtcNow.AddDays(30));

    /// <summary>Действие с учётной записью из последнего начала входа.</summary>
    public AccountActionRequest? LastAction { get; private set; }

    /// <summary>Внешний вход, на который вели при последнем начале входа (kc_idp_hint).</summary>
    public string? LastIdpHint { get; private set; }

    /// <summary>Адрес выхода для браузера (end_session) и что у него спрашивали.</summary>
    public Collection<(string IdToken, Uri PostLogoutRedirect)> BrowserLogouts { get; } = [];

    public Task<Result<Uri, Error>> GetBrowserLogoutUrlAsync(string idToken, Uri postLogoutRedirect, CancellationToken cancellationToken)
    {
        BrowserLogouts.Add((idToken, postLogoutRedirect));
        return Task.FromResult(Result.Success<Uri, Error>(
            new Uri($"http://keycloak.test/logout?id_token_hint={Uri.EscapeDataString(idToken)}&post_logout_redirect_uri={Uri.EscapeDataString(postLogoutRedirect.ToString())}")));
    }

    /// <summary>Приложение последнего входа (оформление страниц входа).</summary>
    public string? LastApp { get; private set; }

    public void Reset()
    {
        LastAuthorization = null;
        LastAction = null;
        Exchanges.Clear();
        Refreshes.Clear();
        Logouts.Clear();
        BrowserLogouts.Clear();
        LastIdpHint = null;
        TokenResult = Tokens("access-1", "refresh-1");
        LogoutResult = UnitResult.Success<Error>();
        LogoutNoticeResult = IdentityProviderErrors.LogoutTokenInvalid();
    }

    public Task<Result<AuthorizationRequest, Error>> CreateAuthorizationRequestAsync(
        Uri redirectUri,
        bool forceLogin,
        AccountActionRequest? action,
        string? app,
        string? idpHint,
        CancellationToken cancellationToken)
    {
        LastIdpHint = idpHint;
        LastAction = action;
        LastApp = app;
        string state = Guid.NewGuid().ToString("N");
        string prompt = forceLogin ? "&prompt=login" : string.Empty;
        LastAuthorization = new AuthorizationRequest(
            new Uri($"http://keycloak.test/auth?state={state}&redirect_uri={Uri.EscapeDataString(redirectUri.ToString())}{prompt}"),
            state,
            $"verifier-{state}");
        return Task.FromResult(Result.Success<AuthorizationRequest, Error>(LastAuthorization));
    }

    public Task<Result<TokenSet, Error>> ExchangeCodeAsync(string code, string codeVerifier, Uri redirectUri, CancellationToken cancellationToken)
    {
        Exchanges.Add((code, codeVerifier, redirectUri));
        return Task.FromResult(TokenResult);
    }

    /// <summary>Не null — обновление токена бросает это исключение (необработанный сбой в запросе).</summary>
    public Exception? RefreshFault { get; set; }

    public Task<Result<TokenSet, Error>> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        if (RefreshFault is not null)
        {
            throw RefreshFault;
        }

        Refreshes.Add(refreshToken);
        return Task.FromResult(TokenResult);
    }

    public Task<Result<LogoutNotice, Error>> ValidateLogoutTokenAsync(string logoutToken, CancellationToken cancellationToken) =>
        Task.FromResult(LogoutNoticeResult);

    public Task<UnitResult<Error>> LogoutAsync(string refreshToken, CancellationToken cancellationToken)
    {
        Logouts.Add(refreshToken);
        return Task.FromResult(LogoutResult);
    }
}
