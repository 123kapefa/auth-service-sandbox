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
    }

    public Task<Result<ExternalLoginProvider, Error>> GetAsync(string alias, CancellationToken cancellationToken) =>
        Task.FromResult(Failure is not null
            ? Result.Failure<ExternalLoginProvider, Error>(Failure)
            : Result.Success<ExternalLoginProvider, Error>(State(alias)));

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

    private ExternalLoginProvider State(string alias) =>
        new(alias, Configured, Configured && Enabled, ClientId, Secret is not null,
            Secret is null ? null : Secret[^4..], Secret is null ? null : DateTimeOffset.UnixEpoch, CALLBACK);
}
