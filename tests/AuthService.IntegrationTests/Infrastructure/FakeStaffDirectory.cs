using System.Collections.ObjectModel;
using AuthService.Core.Abstractions;
using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>Подставной вход сотрудников для проекта: запоминает, для каких адресов просили завести рабочий аккаунт; может отказать.</summary>
public sealed class FakeStaffDirectory : IStaffDirectory
{
    public Collection<(string Channel, string Address)> Requests { get; } = [];

    public bool Unavailable { get; set; }

    public void Reset()
    {
        Requests.Clear();
        Unavailable = false;
    }

    public Task<UnitResult<Error>> EnsureColleagueAccountAsync(string channel, string address, CancellationToken cancellationToken)
    {
        Requests.Add((channel, address));
        return Task.FromResult(Unavailable
            ? UnitResult.Failure(Error.Failure("invitation.staff_unavailable", "Вход сотрудников недоступен."))
            : UnitResult.Success<Error>());
    }
}
