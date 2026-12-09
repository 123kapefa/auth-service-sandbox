using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using AuthService.Domain.AuditLog;
using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.ExternalLogin;

/// <summary>
/// Внешний вход из админки (18.1): состояние провайдеров и сохранение. Всё в Keycloak делает плагин platform-external-login (с откатом при сбое); сервис проверяет форму,
/// пишет в журнал (кто, когда, что изменено — секрета нет ни в записи, ни в метрике, ни в логах) и считает метрику.
/// </summary>
public sealed class ExternalLoginHandler(
    IProjectExternalLogin settings,
    IValidator<SaveExternalLoginRequest> validator,
    AdminAudit audit)
{
    public async Task<Result<IReadOnlyList<ExternalLoginProviderResponse>, Error>> ListAsync(CancellationToken cancellationToken)
    {
        List<ExternalLoginProviderResponse> providers = [];
        foreach (string alias in ExternalLoginRules.PROVIDERS)
        {
            Result<ExternalLoginProvider, Error> provider = await settings.GetAsync(alias, cancellationToken);
            if (provider.IsFailure)
            {
                return provider.Error;
            }

            providers.Add(ToResponse(provider.Value));
        }

        return providers;
    }

    public async Task<Result<ExternalLoginProviderResponse, Error>> SaveAsync(string alias, SaveExternalLoginRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ExternalLoginRules.PROVIDERS.Contains(alias, StringComparer.Ordinal))
        {
            // Метка — не из адреса запроса: иначе любой путь плодил бы значения метки.
            AuthMetrics.ExternalLoginResult("unknown", "not_found");
            return ExternalLoginErrors.UnknownProvider();
        }

        ValidationResult validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            AuthMetrics.ExternalLoginResult(alias, "invalid");
            return validation.ToError();
        }

        Result<ExternalLoginProvider, Error> current = await settings.GetAsync(alias, cancellationToken);
        if (current.IsFailure)
        {
            AuthMetrics.ExternalLoginResult(alias, ResultOf(current.Error));
            return current.Error;
        }

        // Пустое поле — «не менять». Секрет не обрезается и не меняется: проверку формы прошёл ровно тот, что уйдёт в Keycloak.
        string? clientId = string.IsNullOrWhiteSpace(request.ClientId) ? null : request.ClientId.Trim();
        string? secret = string.IsNullOrEmpty(request.ClientSecret) ? null : request.ClientSecret;
        Result<ExternalLoginProvider, Error> saved = await settings.SaveAsync(alias, new SaveExternalLogin(clientId, secret, request.Enabled), cancellationToken);
        if (saved.IsFailure)
        {
            AuthMetrics.ExternalLoginResult(alias, ResultOf(saved.Error));
            return saved.Error;
        }

        AuthMetrics.ExternalLoginResult(alias, "ok");
        await audit.RecordAsync(
            AuditActions.PROJECT_EXTERNAL_LOGIN_CHANGED,
            AuditActions.PROJECT_OBJECT,
            Guid.Empty,
            alias,
            new
            {
                alias,
                clientId = new { old = current.Value.ClientId, @new = saved.Value.ClientId },
                enabled = new { old = current.Value.Enabled, @new = saved.Value.Enabled },
                secretChanged = secret is not null,
            },
            CancellationToken.None);
        return ToResponse(saved.Value);
    }

    private static string ResultOf(Error error) => error.Type switch
    {
        ErrorType.VALIDATION => "invalid",
        ErrorType.CONFLICT => "exists",
        ErrorType.NOT_FOUND => "not_found",
        _ => "error",
    };

    private static ExternalLoginProviderResponse ToResponse(ExternalLoginProvider provider) =>
        new(provider.Alias, provider.Configured, provider.Enabled, provider.ClientId, provider.SecretSet, provider.SecretHint, provider.SecretUpdatedAt, provider.CallbackUrl);
}
