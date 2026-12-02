using AuthService.Core.Features.Admin.UseCases.UserPhone;
using Xunit;

namespace AuthService.UnitTests;

/// <summary>Номер за человека (16.2): те же правила, что у плагина Keycloak (PhoneNormalizerTest) — случаи взяты оттуда.</summary>
public sealed class PhoneNumbersTests
{
    [Theory]
    [InlineData("79990000001", "79990000001")]
    [InlineData("+79990000001", "79990000001")]
    [InlineData("+7 (999) 000-00-01", "79990000001")]
    [InlineData("8 999 000 00 01", "79990000001")]
    [InlineData("9990000001", "79990000001")]
    [InlineData("(999) 000-00-01", "79990000001")]
    [InlineData("+44 20 7946 0958", "442079460958")]
    [InlineData("  +7 999 000-00-01  ", "79990000001")]
    public void Phones_AreNormalizedToLogin(string input, string expected)
    {
        Assert.True(PhoneNumbers.TryToLogin(input, out string login));
        Assert.Equal(expected, login);
    }

    [Theory]
    [InlineData("customer@sandbox.test")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("+7 999")]
    [InlineData("12345")]
    [InlineData("abc123")]
    [InlineData("7999000000112345678")]
    [InlineData(null)]
    public void NotPhones_AreRejected(string? input) => Assert.False(PhoneNumbers.TryToLogin(input, out _));

    [Fact]
    public void E164_AddsPlus() => Assert.Equal("+79990000001", PhoneNumbers.ToE164("79990000001"));

    [Theory]
    [InlineData("79990000001", "+7 *** ***-**-01")]
    [InlineData("442079460958", "+*** ***-**-58")]
    public void Mask_HidesAllButLastTwoDigits(string login, string expected) => Assert.Equal(expected, PhoneNumbers.Mask(login));

    [Theory]
    [InlineData("+79990000001", "customer@sandbox.test", "79990000001")] // номер в атрибуте
    [InlineData(null, "79990000001", "79990000001")] // логин-номер
    [InlineData(null, "customer@sandbox.test", null)] // номера нет
    [InlineData("мусор", "customer@sandbox.test", null)]
    public void CurrentLogin_FromAttributeOrPhoneLogin(string? phone, string username, string? expected) =>
        Assert.Equal(expected, PhoneNumbers.CurrentLogin(phone, username));
}
