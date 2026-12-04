using System.Net;
using AuthService.Core.Features.NewDeviceNotices;
using Microsoft.Extensions.Options;
using Xunit;

namespace AuthService.UnitTests;

/// <summary>Уведомление о новом устройстве (17.2): отпечаток устройства, маскирование адреса, проверка настройки.</summary>
public sealed class NewDeviceNoticeRulesTests
{
    private const string MAC_CHROME_141 = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36";
    private const string MAC_CHROME_150 = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/150.0.0.0 Safari/537.36";

    [Fact]
    public void Fingerprint_BrowserAndSystem_VersionDoesNotMatter()
    {
        Assert.Equal("Chrome · macOS", NewDeviceFingerprint.Of(MAC_CHROME_141));
        Assert.Equal(NewDeviceFingerprint.Of(MAC_CHROME_141), NewDeviceFingerprint.Of(MAC_CHROME_150));
    }

    [Fact]
    public void Fingerprint_UnknownClient_IsUserAgentLowercased_EmptyIsEmpty()
    {
        Assert.Equal("curl/#", NewDeviceFingerprint.Of(" curl/8.5.0 "));
        Assert.Equal("curl/#", NewDeviceFingerprint.Of("CURL/8.5.0"));
        Assert.Equal(string.Empty, NewDeviceFingerprint.Of(null));
        Assert.Equal(string.Empty, NewDeviceFingerprint.Of("  "));
    }

    [Theory]
    [InlineData("curl/8.5.0", "curl/8.6.1")]
    [InlineData("python-requests/2.31.0", "Python-Requests/2.32.3")]
    [InlineData("Googlebot/2.1 (+http://www.google.com/bot.html)", "googlebot/2.2 (+http://www.google.com/bot.html)")]
    public void Fingerprint_FallbackWithoutBrowser_VersionDigitsDoNotMakeNewDevice(string first, string second)
    {
        Assert.Equal(NewDeviceFingerprint.Of(first), NewDeviceFingerprint.Of(second));
        Assert.DoesNotContain(NewDeviceFingerprint.Of(first), char.IsDigit);
    }

    [Fact]
    public void Fingerprint_FallbackDifferentClients_StayDifferent()
    {
        Assert.NotEqual(NewDeviceFingerprint.Of("curl/8.5.0"), NewDeviceFingerprint.Of("wget/1.21"));
    }

    [Theory]
    [InlineData("203.0.113.57", "203.0.*.*")]
    [InlineData("10.1.2.3", "10.1.*.*")]
    [InlineData("::ffff:198.51.100.7", "198.51.*.*")]
    [InlineData("2001:db8:85a3:8d3:1319:8a2e:370:7348", "2001:db8:*")]
    public void MaskedAddress_OnlySubnet_NeverFullIp(string address, string expected)
    {
        string? masked = MaskedAddress.Of(IPAddress.Parse(address));

        Assert.Equal(expected, masked);
        Assert.DoesNotContain(address, masked, StringComparison.Ordinal);
    }

    [Fact]
    public void MaskedAddress_NoAddress_Null() => Assert.Null(MaskedAddress.Of(null));

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(5, true)]
    [InlineData(100, true)]
    [InlineData(-1, false)]
    [InlineData(101, false)]
    public void Options_Validated_OnStart(int perDay, bool valid)
    {
        ValidateOptionsResult result = new NewDeviceNoticeOptionsValidator().Validate(null, new NewDeviceNoticeOptions { NewDeviceMaxPerDay = perDay });

        Assert.Equal(valid, result.Succeeded);
        if (!valid)
        {
            Assert.Contains("Notifications:NewDeviceMaxPerDay", result.FailureMessage, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Options_Default_FivePerDay_ZeroMeansOff()
    {
        Assert.Equal(5, new NewDeviceNoticeOptions().NewDeviceMaxPerDay);
        Assert.True(new NewDeviceNoticeOptions().Enabled);
        Assert.False(new NewDeviceNoticeOptions { NewDeviceMaxPerDay = 0 }.Enabled);
    }

    [Fact]
    public void Options_FirstLoginGraceHours_DefaultOne_RangeChecked()
    {
        Assert.Equal(1, new NewDeviceNoticeOptions().FirstLoginGraceHours);
        Assert.True(new NewDeviceNoticeOptionsValidator().Validate(null, new NewDeviceNoticeOptions { FirstLoginGraceHours = 0 }).Succeeded);
        Assert.True(new NewDeviceNoticeOptionsValidator().Validate(null, new NewDeviceNoticeOptions { FirstLoginGraceHours = NewDeviceNoticeOptions.MAX_FIRST_LOGIN_GRACE_HOURS }).Succeeded);
        Assert.False(new NewDeviceNoticeOptionsValidator().Validate(null, new NewDeviceNoticeOptions { FirstLoginGraceHours = -1 }).Succeeded);
        Assert.False(new NewDeviceNoticeOptionsValidator().Validate(null, new NewDeviceNoticeOptions { FirstLoginGraceHours = NewDeviceNoticeOptions.MAX_FIRST_LOGIN_GRACE_HOURS + 1 }).Succeeded);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("https://id.example.com", true)]
    [InlineData("https://id.example.com/", true)]
    [InlineData("http://localhost:8080", true)]
    [InlineData("http://id.example.com", false)]
    [InlineData("https://user:pass@id.example.com", false)]
    [InlineData("https://id.example.com/path", false)]
    [InlineData("https://id.example.com/?x=1", false)]
    [InlineData("https://id.exa mple.com", false)]
    [InlineData("id.example.com", false)]
    [InlineData("javascript:alert(1)", false)]
    public void Options_PublicBaseUrl_HttpsOriginOnly(string? url, bool valid)
    {
        ValidateOptionsResult result = new NewDeviceNoticeOptionsValidator().Validate(null, new NewDeviceNoticeOptions { PublicBaseUrl = url });

        Assert.Equal(valid, result.Succeeded);
    }
}
