using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.Core.Abstractions;

/// <summary>
/// Вход сотрудников глазами проекта (19.6, ADR 0039): проект приглашает коллегу и узким ключом просит staff завести ему рабочий аккаунт. Ключ умеет только это
/// (право <c>service.colleagues.invite</c>): ни людей, ни права в проектах он не открывает.
/// </summary>
public interface IStaffDirectory
{
    /// <summary>Рабочий аккаунт для адреса есть (создан или уже был). Ошибка — вход сотрудников недоступен или отказал.</summary>
    Task<UnitResult<Error>> EnsureColleagueAccountAsync(string channel, string address, CancellationToken cancellationToken);
}
