using AuthService.Core.Features.Auth.UseCases.SwitchMode;
using Xunit;

namespace AuthService.UnitTests;

/// <summary>Правила включения режима админки при входе (20.7): какой режим и когда возврат — в админку.</summary>
public sealed class AdminModeOnLoginTests
{
    [Theory]
    [InlineData("/admin", true)]
    [InlineData("/admin/", true)]
    [InlineData("/admin/users?x=1#top", true)]
    [InlineData("/admin?x=1", true)]
    [InlineData("https://id.example.com/admin/", false)]
    [InlineData("/admin/../account/", false)]
    [InlineData("/admin\\x", false)]
    [InlineData("/administrator", false)]
    [InlineData("/account/admin/", false)]
    [InlineData("/", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("admin/", false)]
    public void IsAdminReturn(string? returnTo, bool expected) =>
        Assert.Equal(expected, AdminModeOnLogin.IsAdminReturn(returnTo));

    private static readonly string[] _customer = ["profile.view"];
    private static readonly string[] _manager = ["profile.view", "users.view", "users.block"];
    private static readonly string[] _admin = ["profile.view", "users.view", "users.block", "users.roles.manage", "audit.view", "roles.manage", "branding.manage"];
    private static readonly string[] _auditor = ["profile.view", "audit.view"];

    private static string? Choose(params (string Role, string[] Permissions)[] roles) =>
        AdminModeOnLogin.Choose([.. roles.Select(role => (role.Role, (IReadOnlyCollection<string>)role.Permissions))]);

    [Fact]
    public void Choose_AdminAndManager_TakesWiderRole() =>
        Assert.Equal("admin", Choose(("customer", _customer), ("manager", _manager), ("admin", _admin)));

    [Fact]
    public void Choose_OnlyManager_TakesManager() =>
        Assert.Equal("manager", Choose(("customer", _customer), ("manager", _manager)));

    [Fact]
    public void Choose_NewNarrowRoleDoesNotBeatAdmin_EvenThoughCustomRolesSortAfterAdmin() =>
        Assert.Equal("admin", Choose(("customer", _customer), ("admin", _admin), ("auditor", _auditor)));

    [Fact]
    public void Choose_NewRoleBetweenManagerAndAdmin_IsPickedByItsPermissions()
    {
        string[] supervisor = [.. _manager, "audit.view", "invitations.manage"];
        Assert.Equal("supervisor", Choose(("customer", _customer), ("manager", _manager), ("supervisor", supervisor)));
    }

    [Fact]
    public void Choose_OnlyNarrowRole_GetsOnlyItsPart() =>
        Assert.Equal("auditor", Choose(("customer", _customer), ("auditor", _auditor)));

    [Fact]
    public void Choose_NothingOpensTheAdminPanel_ReturnsNull()
    {
        Assert.Null(Choose(("customer", _customer)));
        Assert.Null(Choose(("customer", _customer), ("blocker", ["profile.view", "users.block"])));
        Assert.Null(Choose());
    }

    [Fact]
    public void Choose_EqualRoles_FirstByOrderWins() =>
        Assert.Equal("a", Choose(("a", ["users.view"]), ("b", ["audit.view"])));
}
