namespace AuthService.Core.Features.Installation;

/// <summary>
/// Секция StaffDirectory: как проект обращается ко входу сотрудников, чтобы завести аккаунт приглашаемого коллеги (19.6). Нужна проекту со <c>StaffLogin</c>;
/// ключ — клиент realm <c>staff</c> с единственным правом <c>service.colleagues.invite</c>. Секрет — только из переменной окружения или хранилища секретов.
/// </summary>
public sealed class StaffDirectoryOptions
{
    public const string SECTION_NAME = "StaffDirectory";

    /// <summary>Адрес сервиса входа сотрудников (экземпляр <c>Staff</c>), как его видит проект: https://admin.company.com.</summary>
    public string ServiceUrl { get; init; } = string.Empty;

    /// <summary>Token endpoint realm <c>staff</c>.</summary>
    public string TokenUrl { get; init; } = string.Empty;

    public string ClientId { get; init; } = string.Empty;

    public string ClientSecret { get; init; } = string.Empty;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ServiceUrl) && !string.IsNullOrWhiteSpace(TokenUrl) && !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}
