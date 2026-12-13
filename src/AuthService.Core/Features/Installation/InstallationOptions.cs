namespace AuthService.Core.Features.Installation;

/// <summary>
/// Секция Installation: какой это экземпляр сервиса и какие проекты есть в установке (19.3, ADR 0039).
/// <list type="bullet">
/// <item><see cref="Role"/> = <c>Project</c> (по умолчанию) — обычный экземпляр проекта, как до этапа 19;</item>
/// <item><see cref="Role"/> = <c>Staff</c> — экземпляр входа сотрудников (realm <c>staff</c>, общий адрес админки): вход, список проектов, раздел «Команда».</item>
/// </list>
/// Список проектов — настройка установки, а не права людей: так никому не нужно знать права человека во всех проектах. Каждый проект — код (realm),
/// название и адрес его админки. Новый проект добавляется этой настройкой одной командой на сервере (19.9).
/// </summary>
public sealed class InstallationOptions
{
    public const string SECTION_NAME = "Installation";
    public const string ROLE_PROJECT = "Project";
    public const string ROLE_STAFF = "Staff";

    /// <summary><c>Project</c> или <c>Staff</c>.</summary>
    public string Role { get; init; } = ROLE_PROJECT;

    /// <summary>Проекты установки (только для <c>Staff</c>).</summary>
    public IReadOnlyList<InstallationProject> Projects { get; init; } = [];

    public bool IsStaff => string.Equals(Role, ROLE_STAFF, StringComparison.Ordinal);
}

/// <summary>Проект установки: код (realm), название и внешний адрес проекта (админка — на нём же).</summary>
public sealed class InstallationProject
{
    public string Code { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Url { get; init; } = string.Empty;
}
