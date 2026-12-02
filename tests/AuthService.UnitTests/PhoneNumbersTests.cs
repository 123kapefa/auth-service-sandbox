using AuthService.Core.Features.Admin.UseCases.UserPhone;
using Xunit;

namespace AuthService.UnitTests;

/// <summary>
/// Номер за человека (16.2): те же правила, что у плагина Keycloak. Контракт: список ниже — тот же, что в PhoneNormalizerTest плагина
/// (infra/keycloak/providers/code-login, «контракт с сервисом»); менять случаи нужно в обоих тестах сразу, иначе сервис и плагин разойдутся.
/// </summary>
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
    [InlineData("88002000600", "78002000600")] // «8» вместо «+7» — российский формат: 8 → 7
    [InlineData("1234567890", "71234567890")] // 10 цифр → 7 + номер, что бы ни было дальше
    [InlineData("81312345678", "71312345678")] // 11 цифр на «8» плагин тоже превращает в «7…» (даже если это иностранный номер): известное совпадение, не расхождение
    [InlineData("442079460958", "442079460958")] // 12 цифр на «4» — как есть
    [InlineData("+8 800 200 06 00", "78002000600")]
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
