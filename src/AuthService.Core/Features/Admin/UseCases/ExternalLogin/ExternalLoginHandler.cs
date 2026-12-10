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
    IValidator<SaveEsiaRequest> esiaValidator,
    AdminAudit audit)
{
    private const string ESIA = "esia";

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
        if (!ExternalLoginRules.SECRET_PROVIDERS.Contains(alias, StringComparer.Ordinal))
        {
            // Госуслуги сохраняются своим запросом (SaveEsiaAsync), поэтому общий путь для них — «нет такого провайдера». Метка — не из адреса запроса: иначе любой путь плодил бы значения метки.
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

    /// <summary>Госуслуги: сохранить настройки. Токен сервиса подписи, как секрет Яндекса, нигде не пишется: ни в журнал, ни в метрику; в журнале — адрес сервиса подписи, мнемоника, хэш, среда, «включён» и «токен заменён».</summary>
    public async Task<Result<ExternalLoginProviderResponse, Error>> SaveEsiaAsync(SaveEsiaRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidationResult validation = await esiaValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            AuthMetrics.ExternalLoginResult(ESIA, "invalid");
            return validation.ToError();
        }

        Result<ExternalLoginProvider, Error> current = await settings.GetAsync(ESIA, cancellationToken);
        if (current.IsFailure)
        {
            AuthMetrics.ExternalLoginResult(ESIA, ResultOf(current.Error));
            return current.Error;
        }

        // Пустое поле — «не менять». Токен не обрезается и не меняется: проверку формы прошёл ровно тот, что уйдёт в Keycloak. Среда — строчными, хэш — прописными: как их хранит плагин.
        string? token = string.IsNullOrEmpty(request.SignerToken) ? null : request.SignerToken;
        var save = new SaveEsia(
            Trimmed(request.ClientId), Trimmed(request.SignerUrl), token, request.RemoveSignerToken, Trimmed(request.CertificateHash)?.ToUpperInvariant(),
            Trimmed(request.Environment)?.ToLowerInvariant(), request.Enabled, request.SkipCheck);
        Result<ExternalLoginProvider, Error> saved = await settings.SaveEsiaAsync(save, cancellationToken);
        if (saved.IsFailure)
        {
            AuthMetrics.ExternalLoginResult(ESIA, ResultOf(saved.Error));
            return saved.Error;
        }

        AuthMetrics.ExternalLoginResult(ESIA, "ok");
        await audit.RecordAsync(
            AuditActions.PROJECT_EXTERNAL_LOGIN_CHANGED,
            AuditActions.PROJECT_OBJECT,
            Guid.Empty,
            ESIA,
            new
            {
                alias = ESIA,
                clientId = new { old = current.Value.ClientId, @new = saved.Value.ClientId },
                signerUrl = new { old = current.Value.SignerUrl, @new = saved.Value.SignerUrl },
                certificateHash = new { old = current.Value.CertificateHash, @new = saved.Value.CertificateHash },
                environment = new { old = current.Value.Environment, @new = saved.Value.Environment },
                enabled = new { old = current.Value.Enabled, @new = saved.Value.Enabled },
                tokenChanged = token is not null,
                tokenRemoved = request.RemoveSignerToken == true,
                checkedAt = new { old = current.Value.CheckedAt, @new = saved.Value.CheckedAt },
                skipCheck = request.SkipCheck == true,
                withoutCheck = request.SkipCheck == true && !current.Value.Enabled && saved.Value.Enabled && saved.Value.CheckedAt is null,
            },
            CancellationToken.None);
        return ToResponse(saved.Value);
    }

    /// <summary>Проверка подключения Госуслуг по сохранённым значениям: результат — в журнал (без значений), в метрику; шаги и сообщения плагин делает короткими и без секретов.</summary>
    public async Task<Result<EsiaCheckResponse, Error>> CheckEsiaAsync(CancellationToken cancellationToken)
    {
        Result<EsiaCheckResult, Error> result = await settings.CheckEsiaAsync(cancellationToken);
        if (result.IsFailure)
        {
            AuthMetrics.ExternalLoginCheckResult(string.Equals(ResultOf(result.Error), "invalid", StringComparison.Ordinal) ? "invalid" : "error");
            return result.Error;
        }

        AuthMetrics.ExternalLoginCheckResult(result.Value.Ok ? "ok" : "failed");
        await audit.RecordAsync(
            AuditActions.PROJECT_EXTERNAL_LOGIN_CHECKED,
            AuditActions.PROJECT_OBJECT,
            Guid.Empty,
            ESIA,
            new { alias = ESIA, ok = result.Value.Ok, failedSteps = result.Value.Steps.Where(step => string.Equals(step.Status, "failed", StringComparison.Ordinal)).Select(step => step.Id).ToArray() },
            CancellationToken.None);
        return new EsiaCheckResponse(
            result.Value.Ok, [.. result.Value.Steps.Select(step => new EsiaCheckStepResponse(step.Id, step.Status, step.Message))], result.Value.CheckedAt);
    }

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string ResultOf(Error error) => error.Type switch
    {
        ErrorType.VALIDATION => "invalid",
        ErrorType.CONFLICT => "exists",
        ErrorType.NOT_FOUND => "not_found",
        _ => "error",
    };

    private static ExternalLoginProviderResponse ToResponse(ExternalLoginProvider provider) =>
        new(
            provider.Alias, provider.Configured, provider.Enabled, provider.ClientId, provider.SecretSet, provider.SecretHint, provider.SecretUpdatedAt, provider.CallbackUrl,
            provider.SignerUrl, provider.CertificateHash, provider.Environment, provider.SignerTokenSet, provider.CheckedAt);
}
