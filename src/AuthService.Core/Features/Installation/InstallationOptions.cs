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

    /// <summary>
    /// Вход в админку этого проекта — через вход сотрудников (19.4, ADR 0039): страница входа, открытая из админки (<c>return_to</c> под <c>/admin</c>), сразу ведёт в realm
    /// <c>staff</c> (<c>kc_idp_hint=staff</c>), а «Выйти» завершает и вход сотрудников. Только для <c>Project</c>; на публичной странице входа проекта кнопки входа сотрудников нет.
    /// </summary>
    public bool StaffLogin { get; init; }

    /// <summary>Проекты установки: для переключателя проектов; задаются у <c>Staff</c> и у проекта со <c>StaffLogin</c>.</summary>
    public IReadOnlyList<InstallationProject> Projects { get; init; } = [];

    /// <summary>Список проектов показывается (вход сотрудников и проект, куда сотрудники входят через него).</summary>
    public bool ShowsProjects => IsStaff || StaffLogin;

    public bool IsStaff => string.Equals(Role, ROLE_STAFF, StringComparison.Ordinal);
}

/// <summary>Проект установки: код (realm), название и внешний адрес проекта (админка — на нём же).</summary>
public sealed class InstallationProject
{
    public string Code { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Url { get; init; } = string.Empty;
}
