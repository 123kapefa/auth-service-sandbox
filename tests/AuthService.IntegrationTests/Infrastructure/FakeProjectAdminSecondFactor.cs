using AuthService.Core.Abstractions;
using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>Требование второго фактора для ролей с правами управления в памяти вместо плагина Keycloak. Failure — что вернёт и чтение, и сохранение.</summary>
public sealed class FakeProjectAdminSecondFactor : IProjectAdminSecondFactor
{
    public AdminSecondFactorSettings Current { get; set; } = new(false);

    public int Saves { get; private set; }

    public Error? Failure { get; set; }

    public void Reset()
    {
        Current = new AdminSecondFactorSettings(false);
        Saves = 0;
        Failure = null;
    }

    public Task<Result<AdminSecondFactorSettings, Error>> GetAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Failure is null
            ? Result.Success<AdminSecondFactorSettings, Error>(Current)
            : Result.Failure<AdminSecondFactorSettings, Error>(Failure));

    public Task<Result<AdminSecondFactorSettings, Error>> SetAsync(AdminSecondFactorSettings settings, CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            return Task.FromResult(Result.Failure<AdminSecondFactorSettings, Error>(Failure));
        }

        Current = settings;
        Saves++;
        return Task.FromResult(Result.Success<AdminSecondFactorSettings, Error>(Current));
    }
}
