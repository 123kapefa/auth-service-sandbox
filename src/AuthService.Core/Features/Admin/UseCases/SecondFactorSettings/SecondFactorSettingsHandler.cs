using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Admin.UseCases.AppUserRoles;
using AuthService.Domain.AuditLog;
using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.SecondFactorSettings;

/// <summary>Кто меняет настройку: id и когда вошёл (auth_time).</summary>
public sealed record SecondFactorActor(Guid? Id, DateTimeOffset? AuthenticatedAt);

/// <summary>
/// Второй фактор для ролей с правами управления: включено ли. Хранится в Keycloak (атрибут realm), меняется через плагин; плагин
/// применяет требование при входе. Изменение — в журнал.
/// Менять настройку (и включать, и выключать) можно только после недавнего входа (как выдача ролей и сброс 2FA), а включить — только тому, у кого
/// самого настроен второй фактор (приложение-аутентификатор или ключ доступа): иначе админ закроет вход себе и всем, у кого фактора ещё нет.
/// </summary>
public sealed class SecondFactorSettingsHandler(
    IProjectAdminSecondFactor secondFactor,
    IIdentityAdmin identityAdmin,
    TimeProvider timeProvider,
    IValidator<SetSecondFactorSettingsRequest> validator,
    AdminAudit audit)
{
    /// <summary>Имя «объекта» в журнале: раздел админки.</summary>
    public const string AUDIT_NAME = "Второй фактор для администраторов: настройка изменена";

    public async Task<Result<SecondFactorSettingsResponse, Error>> GetAsync(CancellationToken cancellationToken)
    {
        Result<AdminSecondFactorSettings, Error> current = await secondFactor.GetAsync(cancellationToken);
        return current.IsSuccess ? ToResponse(current.Value) : current.Error;
    }

    public async Task<Result<SecondFactorSettingsResponse, Error>> SetAsync(
        SecondFactorActor actor, SetSecondFactorSettingsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        ValidationResult validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return validation.ToError();
        }

        if (actor.AuthenticatedAt is not { } loggedIn || timeProvider.GetUtcNow() - loggedIn > UserRolesHandler.RecentLogin)
        {
            return AdminErrors.ReauthenticationRequired();
        }

        if (request.Enabled!.Value)
        {
            if (actor.Id is not { } callerId)
            {
                return AdminErrors.ReauthenticationRequired();
            }

            Result<IReadOnlyList<UserCredential>, Error> credentials = await identityAdmin.GetCredentialsAsync(callerId, cancellationToken);
            if (credentials.IsFailure)
            {
                return credentials.Error;
            }

            // Код восстановления без приложения — не фактор: считаются только приложение и ключ доступа.
            if (!credentials.Value.Any(credential => credential.Type is Credentials.OTP or Credentials.PASSKEY))
            {
                return AdminSecondFactorErrors.CallerUnprotected();
            }
        }

        Result<AdminSecondFactorSettings, Error> current = await secondFactor.GetAsync(cancellationToken);
        if (current.IsFailure)
        {
            return current.Error;
        }

        var wanted = new AdminSecondFactorSettings(request.Enabled!.Value);
        if (wanted == current.Value)
        {
            return ToResponse(current.Value);
        }

        Result<AdminSecondFactorSettings, Error> saved = await secondFactor.SetAsync(wanted, cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        await audit.RecordAsync(
            AuditActions.PROJECT_SECOND_FACTOR_CHANGED,
            AuditActions.PROJECT_OBJECT,
            Guid.Empty,
            AUDIT_NAME,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["enabled"] = new { old = current.Value.Enabled, @new = saved.Value.Enabled } },
            CancellationToken.None);
        return ToResponse(saved.Value);
    }

    private static SecondFactorSettingsResponse ToResponse(AdminSecondFactorSettings settings) => new(settings.Enabled);
}
