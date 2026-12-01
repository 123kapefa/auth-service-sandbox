using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using AuthService.Core.Authorization;
using AuthService.Domain.AccountDeletion;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Options;
using PlatformAuth;
using SharedKernel;

namespace AuthService.Core.Features.Admin.UseCases.GetUser;

/// <summary>Карточка пользователя. Нет такого — 404; менеджер и сотрудник — 403, как в боевом сервисе.</summary>
public sealed class GetUserHandler(
    IIdentityAdmin identityAdmin,
    UserAppRoles userRoles,
    IProjectConsent projectConsent,
    IAccountDeletionStore deletions,
    IOptions<JwtAuthenticationOptions> authentication)
{
    public async Task<Result<UserDetailResponse, Error>> Handle(
        Guid userId,
        bool onlyCustomers,
        CancellationToken cancellationToken)
    {
        Result<IdentityUser, Error> user = await identityAdmin.GetUserAsync(userId, cancellationToken);
        if (user.IsFailure)
        {
            return user.Error;
        }

        Result<UserRoles, Error> roles = await userRoles.LoadAsync(userId, authentication.Value.Audience, cancellationToken);
        if (roles.IsFailure)
        {
            return roles.Error;
        }

        if (onlyCustomers && roles.Value.Assigned.Count > 0)
        {
            return AdminErrors.StaffNotAllowed();
        }

        Result<IReadOnlyList<string>, Error> credentials = await identityAdmin.GetCredentialTypesAsync(userId, cancellationToken);
        if (credentials.IsFailure)
        {
            return credentials.Error;
        }

        Result<IReadOnlyList<LoginEvent>, Error> lastLogin =
            await identityAdmin.GetLoginEventsAsync(userId, [LoginEventTypes.LOGIN], 0, 1, cancellationToken);
        if (lastLogin.IsFailure)
        {
            return lastLogin.Error;
        }

        UserConsentResponse? consent = await ConsentAsync(user.Value, cancellationToken);
        AccountDeletionRequest? deletion = await deletions.FindPendingAsync(userId, cancellationToken);

        return new UserDetailResponse(
            user.Value.Id,
            user.Value.Username,
            user.Value.Phone,
            user.Value.Email,
            StaffRoles.Describe(roles.Value.Assigned),
            roles.Value.Modes,
            user.Value.ActiveMode,
            user.Value.CreatedAt,
            !user.Value.Enabled,
            user.Value.RestrictionReason,
            user.Value.RestrictedAt,
            credentials.Value.Contains(Credentials.PASSWORD, StringComparer.Ordinal),
            lastLogin.Value.Count > 0 ? lastLogin.Value[0].Time : null,
            credentials.Value.Intersect(Credentials.TwoFactor, StringComparer.Ordinal).Any(),
            consent,
            deletion?.ScheduledAt);
    }

    // Согласие из атрибутов пользователя; «не актуально» — версия не та, что сейчас у проекта (при включённом согласии).
    // Нет плагина или доступа к настройкам — карточка всё равно открывается, признак не ставим.
    private async Task<UserConsentResponse?> ConsentAsync(IdentityUser user, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(user.ConsentVersion))
        {
            return null;
        }

        Result<ProjectConsentSettings, Error> current = await projectConsent.GetAsync(cancellationToken);
        bool outdated = current.IsSuccess
            && current.Value.Enabled
            && !string.Equals(current.Value.Version, user.ConsentVersion, StringComparison.Ordinal);
        return new UserConsentResponse(user.ConsentVersion, user.ConsentAt, user.ConsentChannel, outdated);
    }
}
