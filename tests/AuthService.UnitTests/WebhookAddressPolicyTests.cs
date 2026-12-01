using System.Net;
using AuthService.Core.Features.Events;
using Xunit;

namespace AuthService.UnitTests;

/// <summary>14.2: куда сервису нельзя слать вебхуки (SSRF): внутренние сети, метаданные облака, не-https, логин в адресе.</summary>
public sealed class WebhookAddressPolicyTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.1.2.3")]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.255")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.254")]
    [InlineData("192.168.0.10")]
    [InlineData("100.64.0.1")] // общая NAT-сеть операторов
    [InlineData("0.0.0.0")]
    [InlineData("0.1.2.3")]
    [InlineData("169.254.169.254")] // метаданные облака
    [InlineData("224.0.0.1")] // multicast
    [InlineData("255.255.255.255")]
    [InlineData("240.0.0.1")] // зарезервировано
    [InlineData("198.18.0.1")] // тестовая сеть
    [InlineData("192.0.0.8")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456::1")]
    [InlineData("ff02::1")]
    [InlineData("::ffff:127.0.0.1")] // IPv4 в обёртке IPv6
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("64:ff9b::7f00:1")] // NAT64: за ним любой IPv4
    [InlineData("2002:7f00:1::1")] // 6to4
    public void InternalAddress_IsForbidden_ByDefault(string address)
    {
        Assert.False(WebhookAddressPolicy.IsAddressAllowed(IPAddress.Parse(address), allowPrivateAddresses: false));
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("93.184.216.34")]
    [InlineData("172.15.0.1")] // перед 172.16/12
    [InlineData("172.32.0.1")] // после 172.16/12
    [InlineData("100.63.0.1")]
    [InlineData("100.128.0.1")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("::ffff:8.8.8.8")]
    public void PublicAddress_IsAllowed(string address)
    {
        Assert.True(WebhookAddressPolicy.IsAddressAllowed(IPAddress.Parse(address), allowPrivateAddresses: false));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("::1")]
    [InlineData("fd00::1")]
    public void PrivateAddress_IsAllowed_WhenOperatorAllowedInternalNetworks(string address)
    {
        Assert.True(WebhookAddressPolicy.IsAddressAllowed(IPAddress.Parse(address), allowPrivateAddresses: true));
    }

    [Theory]
    [InlineData("169.254.169.254")] // метаданные облака закрыты и тогда
    [InlineData("169.254.1.1")]
    [InlineData("fe80::1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    public void LinkLocalAndNonAddresses_AreForbidden_EvenWhenInternalNetworksAreAllowed(string address)
    {
        Assert.False(WebhookAddressPolicy.IsAddressAllowed(IPAddress.Parse(address), allowPrivateAddresses: true));
    }

    [Theory]
    [InlineData("https://hooks.example.com/events", true)]
    [InlineData("https://hooks.example.com:8443/events?x=1", true)]
    [InlineData("https://8.8.8.8/e", true)]
    [InlineData("https://[2606:4700:4700::1111]/e", true)]
    [InlineData("http://hooks.example.com/e", false)] // http — только по настройке
    [InlineData("ftp://hooks.example.com/e", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("gopher://hooks.example.com/", false)]
    [InlineData("https://user@hooks.example.com/e", false)]
    [InlineData("https://user:pass@hooks.example.com/e", false)]
    [InlineData("https://hooks.example.com/e#frag", false)]
    [InlineData("https://127.0.0.1/e", false)]
    [InlineData("https://127.1/e", false)] // сокращённая запись loopback
    [InlineData("https://2130706433/e", false)] // loopback десятичным числом
    [InlineData("https://0x7f.0.0.1/e", false)] // шестнадцатеричная запись
    [InlineData("https://[::1]/e", false)]
    [InlineData("https://[::ffff:10.0.0.1]/e", false)]
    [InlineData("https://169.254.169.254/latest", false)]
    public void Url_DefaultPolicy(string url, bool allowed)
    {
        Assert.Equal(allowed, WebhookAddressPolicy.IsUrlAllowed(new Uri(url), allowHttp: false, allowPrivateAddresses: false, out string? reason));
        Assert.Equal(allowed, reason is null);
    }

    [Fact]
    public void Http_IsAllowed_OnlyWhenOperatorAllowedIt()
    {
        var url = new Uri("http://hooks.example.com/e");

        Assert.False(WebhookAddressPolicy.IsUrlAllowed(url, allowHttp: false, allowPrivateAddresses: false, out _));
        Assert.True(WebhookAddressPolicy.IsUrlAllowed(url, allowHttp: true, allowPrivateAddresses: false, out _));
        Assert.False(WebhookAddressPolicy.IsUrlAllowed(new Uri("http://10.0.0.1/e"), allowHttp: true, allowPrivateAddresses: false, out _));
        Assert.True(WebhookAddressPolicy.IsUrlAllowed(new Uri("http://10.0.0.1/e"), allowHttp: true, allowPrivateAddresses: true, out _));
    }

    [Fact]
    public void RelativeUrl_IsForbidden()
    {
        Assert.False(WebhookAddressPolicy.IsUrlAllowed(new Uri("/events", UriKind.Relative), allowHttp: true, allowPrivateAddresses: true, out string? reason));
        Assert.NotNull(reason);
    }
}
