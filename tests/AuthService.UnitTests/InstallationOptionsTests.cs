using AuthService.Core.Features.Installation;
using Microsoft.Extensions.Options;
using Xunit;

namespace AuthService.UnitTests;

/// <summary>19.3: настройка Installation проверяется при старте — битая ссылка на проект не доходит до людей.</summary>
public sealed class InstallationOptionsTests
{
    private static ValidateOptionsResult Check(InstallationOptions options) => new InstallationOptionsValidator().Validate(null, options);

    private static InstallationProject Project(string code = "shop", string name = "Магазин", string url = "https://shop.company.com") =>
        new() { Code = code, Name = name, Url = url };

    [Fact]
    public void Default_IsProjectInstance_AndValid() => Assert.True(Check(new InstallationOptions()).Succeeded);

    [Fact]
    public void Staff_WithProjects_IsValid() =>
        Assert.True(Check(new InstallationOptions { Role = "Staff", Projects = [Project(), Project("crm", "CRM", "https://crm.company.com")] }).Succeeded);

    [Theory]
    [InlineData("")]
    [InlineData("staff admin")]
    [InlineData("магазин")]
    public void BadCode_Fails(string code) =>
        Assert.True(Check(new InstallationOptions { Role = "Staff", Projects = [Project(code)] }).Failed);

    [Fact]
    public void DuplicateCode_Fails() =>
        Assert.True(Check(new InstallationOptions { Role = "Staff", Projects = [Project(), Project()] }).Failed);

    [Theory]
    [InlineData("")]
    [InlineData("shop.company.com")]
    [InlineData("ftp://shop.company.com")]
    [InlineData("https://user:pass@shop.company.com")]
    public void BadUrl_Fails(string url) =>
        Assert.True(Check(new InstallationOptions { Role = "Staff", Projects = [Project(url: url)] }).Failed);

    [Fact]
    public void UnknownRole_Fails() => Assert.True(Check(new InstallationOptions { Role = "Admin" }).Failed);

    [Fact]
    public void ProjectsOnPlainProjectInstance_Fail() =>
        Assert.True(Check(new InstallationOptions { Projects = [Project()] }).Failed);

    [Fact]
    public void StaffLogin_OnProjectInstance_IsValid() => Assert.True(Check(new InstallationOptions { StaffLogin = true }).Succeeded);

    [Fact]
    public void StaffLogin_OnStaffInstance_Fails() => Assert.True(Check(new InstallationOptions { Role = "Staff", StaffLogin = true }).Failed);

    [Fact]
    public void ProjectsOnProjectWithStaffLogin_AreValid_ForTheSwitcher() =>
        Assert.True(Check(new InstallationOptions { StaffLogin = true, Projects = [Project()] }).Succeeded);
}
