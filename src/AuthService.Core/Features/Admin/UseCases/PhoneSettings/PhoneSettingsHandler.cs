using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using AuthService.Domain.AuditLog;
using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.PhoneSettings;

/// <summary>
/// Поле номера проекта: страна по умолчанию. Хранится в Keycloak (realm), меняется через плагин platform-phone; страница входа читает её
/// вместе с оформлением. Разрешённые страны — страны кодов проекта: здесь только показываются. Изменение — в журнал.
/// </summary>
public sealed class PhoneSettingsHandler(IProjectPhone phone, IValidator<SetPhoneSettingsRequest> validator, AdminAudit audit)
{
    /// <summary>Имя «объекта» в журнале: раздел админки.</summary>
    public const string AUDIT_NAME = "Поле номера: настройки изменены";

    public async Task<Result<PhoneSettingsResponse, Error>> GetAsync(CancellationToken cancellationToken)
    {
        Result<ProjectPhoneSettings, Error> current = await phone.GetAsync(cancellationToken);
        return current.IsSuccess ? ToResponse(current.Value) : current.Error;
    }

    public async Task<Result<PhoneSettingsResponse, Error>> SetAsync(SetPhoneSettingsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidationResult validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return validation.ToError();
        }

        Result<ProjectPhoneSettings, Error> current = await phone.GetAsync(cancellationToken);
        if (current.IsFailure)
        {
            return current.Error;
        }

        string wanted = request.DefaultCountry!;
        if (string.Equals(wanted, current.Value.DefaultCountry, StringComparison.Ordinal))
        {
            return ToResponse(current.Value);
        }

        Result<ProjectPhoneSettings, Error> saved = await phone.SetAsync(wanted, cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        await audit.RecordAsync(
            AuditActions.PROJECT_PHONE_CHANGED,
            AuditActions.PROJECT_OBJECT,
            Guid.Empty,
            AUDIT_NAME,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["defaultCountry"] = new { old = current.Value.DefaultCountry, @new = saved.Value.DefaultCountry } },
            CancellationToken.None);
        return ToResponse(saved.Value);
    }

    private static PhoneSettingsResponse ToResponse(ProjectPhoneSettings settings) =>
        new(
            settings.DefaultCountry,
            [.. settings.Countries.Select(ToItem)],
            [.. settings.Catalog.Select(ToItem)]);

    private static PhoneCountryResponse ToItem(ProjectPhoneCountry country) => new(country.Code, country.Name, country.Dial);
}
