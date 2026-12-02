using AuthService.Core.Abstractions;
using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>Проверка паролей по базам утечек в памяти вместо плагина Keycloak. Failure — что вернёт и чтение, и сохранение.</summary>
public sealed class FakeProjectPwnedPasswords : IProjectPwnedPasswords
{
    public ProjectPwnedPasswordsSettings Current { get; set; } = Default();

    public int Saves { get; private set; }

    public Error? Failure { get; set; }

    public static ProjectPwnedPasswordsSettings Default() => new(true, true);

    public void Reset()
    {
        Current = Default();
        Saves = 0;
        Failure = null;
    }

    public Task<Result<ProjectPwnedPasswordsSettings, Error>> GetAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Failure is null
            ? Result.Success<ProjectPwnedPasswordsSettings, Error>(Current)
            : Result.Failure<ProjectPwnedPasswordsSettings, Error>(Failure));

    public Task<Result<ProjectPwnedPasswordsSettings, Error>> SetAsync(bool enabled, CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            return Task.FromResult(Result.Failure<ProjectPwnedPasswordsSettings, Error>(Failure));
        }

        Current = Current with { Enabled = enabled };
        Saves++;
        return Task.FromResult(Result.Success<ProjectPwnedPasswordsSettings, Error>(Current));
    }
}
