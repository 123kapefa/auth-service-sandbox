using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using AuthService.Domain.AuditLog;
using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.SecondFactorSettings;

/// <summary>
/// Второй фактор для ролей с правами управления: включено ли. Хранится в Keycloak (атрибут realm), меняется через плагин; плагин
/// применяет требование при входе. Изменение — в журнал.
/// </summary>
public sealed class SecondFactorSettingsHandler(
    IProjectAdminSecondFactor secondFactor,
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

    public async Task<Result<SecondFactorSettingsResponse, Error>> SetAsync(SetSecondFactorSettingsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidationResult validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return validation.ToError();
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
