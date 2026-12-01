using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using AuthService.Domain.AuditLog;
using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.Consent;

/// <summary>
/// Согласие на обработку персональных данных: включено ли, версия документа, ссылка и текст. Хранятся в Keycloak (realm),
/// меняются через плагин; плагин спрашивает согласие при входе. Изменение — в журнал: только «включено» и версия, без
/// ссылки и текста документа.
/// </summary>
public sealed class ConsentSettingsHandler(IProjectConsent consent, IValidator<SetConsentSettingsRequest> validator, AdminAudit audit)
{
    /// <summary>Имя «объекта» в журнале: раздел админки.</summary>
    public const string AUDIT_NAME = "Согласие: настройки изменены";

    public async Task<Result<ConsentSettingsResponse, Error>> GetAsync(CancellationToken cancellationToken)
    {
        Result<ProjectConsentSettings, Error> current = await consent.GetAsync(cancellationToken);
        return current.IsSuccess ? ToResponse(current.Value) : current.Error;
    }

    public async Task<Result<ConsentSettingsResponse, Error>> SetAsync(SetConsentSettingsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidationResult validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return validation.ToError();
        }

        Result<ProjectConsentSettings, Error> current = await consent.GetAsync(cancellationToken);
        if (current.IsFailure)
        {
            return current.Error;
        }

        var wanted = new ProjectConsentSettings(
            request.Enabled!.Value,
            request.Version?.Trim() ?? string.Empty,
            request.Url?.Trim() ?? string.Empty,
            string.IsNullOrWhiteSpace(request.Text) ? null : request.Text.Trim());
        if (wanted == current.Value)
        {
            return ToResponse(current.Value);
        }

        Result<ProjectConsentSettings, Error> saved = await consent.SetAsync(wanted, cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        // В журнал — только включено и версия: ссылка и текст документа в записи не нужны.
        var changes = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (current.Value.Enabled != saved.Value.Enabled)
        {
            changes["enabled"] = new { old = current.Value.Enabled, @new = saved.Value.Enabled };
        }

        if (!string.Equals(current.Value.Version, saved.Value.Version, StringComparison.Ordinal))
        {
            changes["version"] = new { old = current.Value.Version, @new = saved.Value.Version };
        }

        // Поменялась только ссылка или текст — запись всё равно нужна: настройки изменены.
        if (changes.Count == 0)
        {
            changes["version"] = new { old = current.Value.Version, @new = saved.Value.Version };
        }

        await audit.RecordAsync(
            AuditActions.PROJECT_CONSENT_CHANGED,
            AuditActions.PROJECT_OBJECT,
            Guid.Empty,
            AUDIT_NAME,
            changes,
            CancellationToken.None);
        return ToResponse(saved.Value);
    }

    private static ConsentSettingsResponse ToResponse(ProjectConsentSettings settings) =>
        new(settings.Enabled, settings.Version, settings.Url, settings.Text);
}
