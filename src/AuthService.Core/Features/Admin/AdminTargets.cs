using AuthService.Core.Abstractions;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Options;
using PlatformAuth;
using SharedKernel;

namespace AuthService.Core.Features.Admin;

/// <summary>С кем работает админка: пользователь существует (иначе 404), менеджеру — только покупатели (иначе 403).</summary>
public sealed class AdminTargets(IIdentityAdmin identityAdmin, UserAppRoles userRoles, IOptions<JwtAuthenticationOptions> authentication)
{
    /// <summary>
    /// Цель изменения (не чтения): всё, что делает <see cref="FindAsync"/>, и отказ для защищённого владельца, если действие совершает не он сам
    /// (свои действия над собой ограничивают отдельные правила: нельзя блокировать, менять роль и т. д.). Чтение карточки, сессий и способов входа
    /// защита не касается: админ видит владельца, но не меняет.
    /// </summary>
    public async Task<Result<IdentityUser, Error>> FindForChangeAsync(Guid? actorId, Guid userId, bool onlyCustomers, CancellationToken cancellationToken)
    {
        Result<IdentityUser, Error> user = await FindAsync(userId, onlyCustomers, cancellationToken);
        return user.IsSuccess && user.Value.OwnerProtected && actorId != userId ? AdminErrors.OwnerProtected() : user;
    }

    /// <summary>
    /// Как <see cref="FindForChangeAsync"/>, но для действия, которое может только улучшить доступ (разблокировать, открыть доступ): защищённого владельца
    /// оно не касается, если <paramref name="worsens"/> — false. Владелец сам менять свой доступ не может, поэтому улучшать его должны другие.
    /// </summary>
    public Task<Result<IdentityUser, Error>> FindForChangeAsync(
        Guid? actorId, Guid userId, bool onlyCustomers, bool worsens, CancellationToken cancellationToken) =>
        worsens ? FindForChangeAsync(actorId, userId, onlyCustomers, cancellationToken) : FindAsync(userId, onlyCustomers, cancellationToken);

    public async Task<Result<IdentityUser, Error>> FindAsync(Guid userId, bool onlyCustomers, CancellationToken cancellationToken)
    {
        Result<IdentityUser, Error> user = await identityAdmin.GetUserAsync(userId, cancellationToken);
        if (user.IsFailure || !onlyCustomers)
        {
            return user;
        }

        Result<UserRoles, Error> roles = await userRoles.LoadAsync(userId, authentication.Value.Audience, cancellationToken);
        if (roles.IsFailure)
        {
            return roles.Error;
        }

        return roles.Value.Assigned.Count > 0 ? AdminErrors.StaffNotAllowed() : user;
    }
}
