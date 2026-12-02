using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using AuthService.Domain.AuditLog;
using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.PwnedPasswords;

/// <summary>
/// Проверка паролей по базам утечек: включена ли политика паролей проекта. Хранится в Keycloak (политика паролей realm), меняется
/// через плагин. Изменение — в журнал действий.
/// </summary>
public sealed class PwnedPasswordSettingsHandler(
    IProjectPwnedPasswords pwned, IValidator<SetPwnedPasswordSettingsRequest> validator, AdminAudit audit)
{
    /// <summary>Имя «объекта» в журнале: раздел админки.</summary>
    public const string AUDIT_NAME = "Проверка паролей по базам утечек: настройка изменена";

    public async Task<Result<PwnedPasswordSettingsResponse, Error>> GetAsync(CancellationToken cancellationToken)
    {
        Result<ProjectPwnedPasswordsSettings, Error> current = await pwned.GetAsync(cancellationToken);
        return current.IsSuccess ? ToResponse(current.Value) : current.Error;
    }

    public async Task<Result<PwnedPasswordSettingsResponse, Error>> SetAsync(SetPwnedPasswordSettingsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidationResult validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return validation.ToError();
        }

        Result<ProjectPwnedPasswordsSettings, Error> current = await pwned.GetAsync(cancellationToken);
        if (current.IsFailure)
        {
            return current.Error;
        }

        bool wanted = request.Enabled!.Value;
        if (wanted == current.Value.Enabled)
        {
            return ToResponse(current.Value);
        }

        Result<ProjectPwnedPasswordsSettings, Error> saved = await pwned.SetAsync(wanted, cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        await audit.RecordAsync(
            AuditActions.PROJECT_PWNED_PASSWORDS_CHANGED,
            AuditActions.PROJECT_OBJECT,
            Guid.Empty,
            AUDIT_NAME,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["enabled"] = new { old = current.Value.Enabled, @new = saved.Value.Enabled } },
            CancellationToken.None);
        return ToResponse(saved.Value);
    }

    private static PwnedPasswordSettingsResponse ToResponse(ProjectPwnedPasswordsSettings settings) =>
        new(settings.Enabled, settings.Available);
}
