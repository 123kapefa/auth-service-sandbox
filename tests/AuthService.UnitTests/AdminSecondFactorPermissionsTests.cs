using System.Text.RegularExpressions;
using AuthService.Core.Features.Admin.UseCases.AppUserRoles;
using Xunit;

namespace AuthService.UnitTests;

/// <summary>
/// Привилегированные права, при которых нужен второй фактор (17.1), заданы дважды: в сервисе (<see cref="UserRolesHandler.PrivilegedPermissions"/> — те же,
/// на которые требуется недавний вход при выдаче ролей) и в плагине Keycloak (AdminSecondFactorRules.PRIVILEGED_PERMISSIONS). Списки обязаны совпадать.
/// </summary>
public sealed partial class AdminSecondFactorPermissionsTests
{
    private const string PLUGIN_RULES = "infra/keycloak/providers/code-login/src/main/java/platform/keycloak/auth/AdminSecondFactorRules.java";

    [Fact]
    public void PluginList_MatchesServiceList()
    {
        string source = File.ReadAllText(Path.Combine(RepositoryRoot(), PLUGIN_RULES));

        Match list = PermissionsList().Match(source);

        Assert.True(list.Success, "В AdminSecondFactorRules.java не найден список PRIVILEGED_PERMISSIONS.");
        string[] plugin = [.. Quoted().Matches(list.Groups["items"].Value).Select(match => match.Groups["value"].Value)];
        Assert.Equal(UserRolesHandler.PrivilegedPermissions.Order(StringComparer.Ordinal), plugin.Order(StringComparer.Ordinal));
    }

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AuthService.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Корень репозитория (AuthService.slnx) не найден.");
    }

    [GeneratedRegex(@"PRIVILEGED_PERMISSIONS\s*=\s*List\.of\((?<items>[^)]*)\)", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 2000)]
    private static partial Regex PermissionsList();

    [GeneratedRegex("\"(?<value>[^\"]+)\"", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 2000)]
    private static partial Regex Quoted();
}
