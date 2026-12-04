using AuthService.Core.Abstractions;
using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>Поле номера проекта (страна по умолчанию) в памяти вместо плагина Keycloak. Failure — что вернёт и чтение, и сохранение.</summary>
public sealed class FakeProjectPhone : IProjectPhone
{
    private static readonly ProjectPhoneCountry s_russia = new("RU", "Россия", "7");
    private static readonly ProjectPhoneCountry s_kazakhstan = new("KZ", "Казахстан", "7");
    private static readonly ProjectPhoneCountry s_belarus = new("BY", "Беларусь", "375");

    public string DefaultCountry { get; set; } = "RU";

    public int Saves { get; private set; }

    public Error? Failure { get; set; }

    public void Reset()
    {
        DefaultCountry = "RU";
        Saves = 0;
        Failure = null;
    }

    public Task<Result<ProjectPhoneSettings, Error>> GetAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Failure is null
            ? Result.Success<ProjectPhoneSettings, Error>(Current())
            : Result.Failure<ProjectPhoneSettings, Error>(Failure));

    public Task<Result<ProjectPhoneSettings, Error>> SetAsync(string defaultCountry, CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            return Task.FromResult(Result.Failure<ProjectPhoneSettings, Error>(Failure));
        }

        DefaultCountry = defaultCountry;
        Saves++;
        return Task.FromResult(Result.Success<ProjectPhoneSettings, Error>(Current()));
    }

    private ProjectPhoneSettings Current() => new(DefaultCountry, [s_russia, s_kazakhstan], [s_russia, s_belarus, s_kazakhstan]);
}
