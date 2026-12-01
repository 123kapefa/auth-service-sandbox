using AuthService.Core.Abstractions;
using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>Настройки согласия проекта в памяти вместо плагина Keycloak. Failure — что вернёт и чтение, и сохранение.</summary>
public sealed class FakeProjectConsent : IProjectConsent
{
    public ProjectConsentSettings Current { get; set; } = Default();

    public int Saves { get; private set; }

    public Error? Failure { get; set; }

    public static ProjectConsentSettings Default() => new(false, string.Empty, string.Empty, null);

    public void Reset()
    {
        Current = Default();
        Saves = 0;
        Failure = null;
    }

    public Task<Result<ProjectConsentSettings, Error>> GetAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Failure is null
            ? Result.Success<ProjectConsentSettings, Error>(Current)
            : Result.Failure<ProjectConsentSettings, Error>(Failure));

    public Task<Result<ProjectConsentSettings, Error>> SetAsync(ProjectConsentSettings settings, CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            return Task.FromResult(Result.Failure<ProjectConsentSettings, Error>(Failure));
        }

        Current = settings;
        Saves++;
        return Task.FromResult(Result.Success<ProjectConsentSettings, Error>(Current));
    }
}
