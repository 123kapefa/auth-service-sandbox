using System.Collections.ObjectModel;
using AuthService.Core.Abstractions;
using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>
/// Внешний вход проекта в памяти вместо плагина Keycloak platform-external-login. Как плагин: пустое поле — «не менять», включить без секрета и Client ID нельзя,
/// секрет наружу не отдаётся (только «задан» и последние 4 знака). Failure — что вернёт любой вызов; Secret — что «лежит в Keycloak» (проверка, что сохранён ровно тот).
/// </summary>
public sealed class FakeProjectExternalLogin : IProjectExternalLogin
{
    public const string CALLBACK = "https://keycloak.example.com/realms/shop/broker/yandex/endpoint";

    public string? ClientId { get; private set; }

    public string? Secret { get; private set; }

    public bool Enabled { get; private set; }

    public bool Configured { get; private set; }

    public Error? Failure { get; set; }

    public int Writes { get; private set; }

    /// <summary>Какой секрет приходил на каждое сохранение (null — «не менять»).</summary>
    public Collection<string?> SecretsReceived { get; } = [];

    public void Reset()
    {
        ClientId = null;
        Secret = null;
        Enabled = false;
        Configured = false;
        Failure = null;
        Writes = 0;
        SecretsReceived.Clear();
        EsiaConfigured = false;
        EsiaEnabled = false;
        EsiaClientId = null;
        EsiaSignerUrl = null;
        EsiaToken = null;
        EsiaHash = null;
        EsiaEnvironment = null;
        EsiaCheckedAt = null;
        EsiaCheckFailsAt = null;
        EsiaChecks = 0;
    }

    public Task<Result<ExternalLoginProvider, Error>> GetAsync(string alias, CancellationToken cancellationToken) =>
        Task.FromResult(Failure is not null
            ? Result.Failure<ExternalLoginProvider, Error>(Failure)
            : Result.Success<ExternalLoginProvider, Error>(string.Equals(alias, "esia", StringComparison.Ordinal) ? EsiaState() : State(alias)));

    public Task<Result<ExternalLoginProvider, Error>> SaveAsync(string alias, SaveExternalLogin save, CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            return Task.FromResult(Result.Failure<ExternalLoginProvider, Error>(Failure));
        }

        string? clientId = save.ClientId ?? ClientId;
        string? secret = save.ClientSecret ?? Secret;
        bool enabled = save.Enabled ?? (!Configured || Enabled);
        if (!Configured && (save.ClientId is null || save.ClientSecret is null))
        {
            return Task.FromResult(Result.Failure<ExternalLoginProvider, Error>(
                ExternalLoginErrors.Rejected("Client ID и секрет нужны при первом сохранении.", save.ClientId is null ? "clientId" : "clientSecret")));
        }

        if (enabled && secret is null)
        {
            return Task.FromResult(Result.Failure<ExternalLoginProvider, Error>(ExternalLoginErrors.Rejected("Чтобы включить вход, задайте секрет.", "clientSecret")));
        }

        ClientId = clientId;
        Secret = secret;
        Enabled = enabled;
        Configured = true;
        Writes++;
        SecretsReceived.Add(save.ClientSecret);
        return Task.FromResult(Result.Success<ExternalLoginProvider, Error>(State(alias)));
    }

    // ---------- Госуслуги: ведёт себя как плагин (создаётся выключенным; включить — после проверки или с обходом; правка полей сбрасывает проверку) ----------

    public bool EsiaConfigured { get; private set; }

    public bool EsiaEnabled { get; private set; }

    public string? EsiaClientId { get; private set; }

    public string? EsiaSignerUrl { get; private set; }

    public string? EsiaToken { get; private set; }

    public string? EsiaHash { get; private set; }

    public string? EsiaEnvironment { get; private set; }

    public DateTimeOffset? EsiaCheckedAt { get; private set; }

    /// <summary>Что вернёт следующая проверка: null — пройдёт; иначе — шаг с этим id провалится.</summary>
    public string? EsiaCheckFailsAt { get; set; }

    public int EsiaChecks { get; private set; }

    public Task<Result<ExternalLoginProvider, Error>> SaveEsiaAsync(SaveEsia save, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (Failure is not null)
        {
            return Task.FromResult(Result.Failure<ExternalLoginProvider, Error>(Failure));
        }

        if (!EsiaConfigured && (save.ClientId is null || save.SignerUrl is null || save.CertificateHash is null || save.Environment is null))
        {
            return Task.FromResult(Result.Failure<ExternalLoginProvider, Error>(ExternalLoginErrors.Rejected("Нужны мнемоника, адрес сервиса подписи, хэш сертификата и среда.", "clientId")));
        }

        bool changed = !EsiaConfigured
            || (save.ClientId is not null && save.ClientId != EsiaClientId) || (save.SignerUrl is not null && save.SignerUrl != EsiaSignerUrl)
            || (save.CertificateHash is not null && !string.Equals(save.CertificateHash, EsiaHash, StringComparison.OrdinalIgnoreCase))
            || (save.Environment is not null && save.Environment != EsiaEnvironment) || save.SignerToken is not null || save.RemoveSignerToken == true;
        bool wasEnabled = EsiaConfigured && EsiaEnabled;
        DateTimeOffset? checkedAt = changed ? null : EsiaCheckedAt;
        bool enabled = save.Enabled ?? wasEnabled;
        if (enabled && !wasEnabled && checkedAt is null && save.SkipCheck != true)
        {
            return Task.FromResult(Result.Failure<ExternalLoginProvider, Error>(
                ExternalLoginErrors.Rejected("Сначала пройдите проверку подключения: включить вход без проверки нельзя.", "enabled")));
        }

        EsiaClientId = save.ClientId ?? EsiaClientId;
        EsiaSignerUrl = save.SignerUrl ?? EsiaSignerUrl;
        EsiaHash = save.CertificateHash?.ToUpperInvariant() ?? EsiaHash;
        EsiaEnvironment = save.Environment ?? EsiaEnvironment;
        EsiaToken = save.RemoveSignerToken == true ? null : save.SignerToken ?? EsiaToken;
        EsiaCheckedAt = checkedAt;
        EsiaEnabled = enabled;
        EsiaConfigured = true;
        Writes++;
        SecretsReceived.Add(save.SignerToken);
        return Task.FromResult(Result.Success<ExternalLoginProvider, Error>(EsiaState()));
    }

    public Task<Result<EsiaCheckResult, Error>> CheckEsiaAsync(CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            return Task.FromResult(Result.Failure<EsiaCheckResult, Error>(Failure));
        }

        if (!EsiaConfigured)
        {
            return Task.FromResult(Result.Failure<EsiaCheckResult, Error>(ExternalLoginErrors.Rejected("Сначала сохраните настройки.", "signerUrl")));
        }

        EsiaChecks++;
        List<EsiaCheckStep> steps = [];
        foreach (string id in new[] { "signer", "signature", "certificate" })
        {
            bool fails = string.Equals(EsiaCheckFailsAt, id, StringComparison.Ordinal);
            steps.Add(new EsiaCheckStep(id, fails ? "failed" : "ok", fails ? "Шаг не прошёл." : "Шаг прошёл."));
            if (fails)
            {
                break;
            }
        }

        bool ok = EsiaCheckFailsAt is null;
        EsiaCheckedAt = ok ? DateTimeOffset.UnixEpoch.AddDays(20000) : null;
        return Task.FromResult(Result.Success<EsiaCheckResult, Error>(new EsiaCheckResult(ok, steps, EsiaCheckedAt)));
    }

    private ExternalLoginProvider EsiaState() =>
        new("esia", EsiaConfigured, EsiaConfigured && EsiaEnabled, EsiaClientId, false, null, null, CALLBACK.Replace("yandex", "esia", StringComparison.Ordinal),
            EsiaSignerUrl, EsiaHash, EsiaEnvironment, EsiaToken is not null, EsiaCheckedAt);

    private ExternalLoginProvider State(string alias) =>
        new(alias, Configured, Configured && Enabled, ClientId, Secret is not null,
            Secret is null ? null : Secret[^4..], Secret is null ? null : DateTimeOffset.UnixEpoch, CALLBACK);
}
