using AuthService.Core.Abstractions;
using CSharpFunctionalExtensions;
using SharedKernel;
using PlatformAuth.Revocation;

namespace AuthService.Core.Features.Auth.UseCases.Logout;

/// <summary>Итог выхода: сессия завершена (или уже закрыта) и, если нужно, куда увести браузер, чтобы завершить и вход сотрудников.</summary>
public sealed record LogoutOutcome(Uri? RedirectTo);

/// <summary>Завершение сессии в Keycloak. Уже закрытая сессия — тоже успешный выход.</summary>
public sealed class LogoutHandler(IIdentityProvider identityProvider, ITokenRevocationStore revocations)
{
    /// <param name="refreshToken">refresh-токен из cookie: по нему Keycloak завершает сессию.</param>
    /// <param name="sessionId">sid текущего access-токена: его токены отзываются сразу (null — токена нет или истёк).</param>
    /// <param name="cancellationToken">Отмена запроса.</param>
    public async Task<UnitResult<Error>> Handle(string? refreshToken, string? sessionId, CancellationToken cancellationToken)
    {
        Result<LogoutOutcome, Error> outcome = await HandleAsync(refreshToken, sessionId, idToken: null, postLogoutRedirect: null, cancellationToken);
        return outcome.IsFailure ? outcome.Error : UnitResult.Success<Error>();
    }

    /// <param name="idToken">ID-токен из cookie (только при входе в админку через вход сотрудников): есть он и адрес возврата — выход ведёт браузер на end_session Keycloak,
    /// и тот завершает сессию проекта вместе с входом сотрудников (19.4). Не вышло получить адрес — обычный выход по refresh-токену.</param>
    /// <param name="postLogoutRedirect">Куда вернуть браузер после выхода.</param>
    public async Task<Result<LogoutOutcome, Error>> HandleAsync(
        string? refreshToken, string? sessionId, string? idToken, Uri? postLogoutRedirect, CancellationToken cancellationToken)
    {
        if (sessionId is not null)
        {
            await revocations.RevokeSessionAsync(sessionId, cancellationToken);
        }

        if (idToken is not null && postLogoutRedirect is not null)
        {
            // ID-токен из cookie мог устареть (человек долго не заходил): Keycloak по просроченному не находит сессию и вход сотрудников остался бы живым, хотя
            // браузер вернётся на сайт как после обычного выхода. Свежий ID-токен — из обновления по refresh-токену; не вышло (сессия уже закрыта) — берём тот, что есть.
            if (refreshToken is not null)
            {
                Result<TokenSet, Error> fresh = await identityProvider.RefreshAsync(refreshToken, cancellationToken);
                if (fresh.IsSuccess && fresh.Value.IdToken is { } freshId)
                {
                    idToken = freshId;
                    refreshToken = fresh.Value.RefreshToken;
                }
            }

            Result<Uri, Error> url = await identityProvider.GetBrowserLogoutUrlAsync(idToken, postLogoutRedirect, cancellationToken);
            if (url.IsSuccess)
            {
                // Сессию проекта завершает сам Keycloak по этому переходу (и сообщает сервису back-channel logout): прямой выход по refresh-токену здесь
                // убил бы сессию раньше, и до входа сотрудников выход не дошёл бы.
                return new LogoutOutcome(url.Value);
            }
        }

        if (refreshToken is null)
        {
            return new LogoutOutcome(null);
        }

        UnitResult<Error> logout = await identityProvider.LogoutAsync(refreshToken, cancellationToken);
        return logout.IsFailure && logout.Error.Type != ErrorType.AUTHENTICATION
            ? logout.Error
            : new LogoutOutcome(null);
    }
}
