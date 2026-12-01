using AuthService.Core.Abstractions;
using CSharpFunctionalExtensions;
using PlatformAuth.Revocation;
using SharedKernel;

namespace AuthService.Core.Features.Admin;

/// <summary>
/// Завершить все сессии пользователя и сразу отозвать их токены: блокировка, смена роли, «выйти везде».
/// Сессии запоминаются до завершения и получают отметки по sid — их токены отклоняются независимо от секунды выдачи,
/// а новый вход (новая сессия) не задевается. Отметка по времени на пользователя — для токенов без sid.
/// </summary>
public sealed class AccessRevoker(IIdentityAdmin identityAdmin, ITokenRevocationStore revocations, TimeProvider timeProvider)
{
    public async Task<UnitResult<Error>> EndAllSessionsAsync(Guid userId, CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<IdentitySession>, Error> sessions = await identityAdmin.GetSessionsAsync(userId, cancellationToken);
        if (sessions.IsFailure)
        {
            return sessions.Error;
        }

        UnitResult<Error> loggedOut = await identityAdmin.LogoutUserAsync(userId, cancellationToken);
        if (loggedOut.IsFailure)
        {
            return loggedOut;
        }

        await revocations.RevokeUserAsync(userId.ToString(), timeProvider.GetUtcNow(), cancellationToken);
        foreach (IdentitySession session in sessions.Value)
        {
            await revocations.RevokeSessionAsync(session.Id, cancellationToken);
        }

        return UnitResult.Success<Error>();
    }

    /// <summary>Номера сессий пользователя, чтобы после удаления аккаунта отозвать их токены по sid. Не получилось прочитать — пусто (останется отметка на пользователя).</summary>
    public async Task<IReadOnlyList<string>> SessionIdsAsync(Guid userId, CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<IdentitySession>, Error> sessions = await identityAdmin.GetSessionsAsync(userId, cancellationToken);
        return sessions.IsSuccess ? [.. sessions.Value.Select(session => session.Id)] : [];
    }

    /// <summary>
    /// Отозвать доступ уже удалённого пользователя: отметка на пользователя и на каждую его сессию (<paramref name="sessionIds"/> — из <see cref="SessionIdsAsync"/>
    /// до удаления). Завершать сессии в Keycloak не нужно — они ушли вместе с пользователем. Повтор безопасен: это запись отметок, срок жизни которых
    /// равен сроку жизни токена, и новая отметка просто заменяет прежнюю.
    /// </summary>
    public async Task RevokeDeletedUserAsync(Guid userId, IReadOnlyList<string> sessionIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sessionIds);
        await revocations.RevokeUserAsync(userId.ToString(), timeProvider.GetUtcNow(), cancellationToken);
        foreach (string sessionId in sessionIds)
        {
            await revocations.RevokeSessionAsync(sessionId, cancellationToken);
        }
    }
}
