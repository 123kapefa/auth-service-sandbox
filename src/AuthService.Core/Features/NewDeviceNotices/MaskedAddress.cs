using System.Net;
using System.Net.Sockets;

namespace AuthService.Core.Features.NewDeviceNotices;

/// <summary>Адрес входа в письме — только подсеть, без точного IP: IPv4 «203.0.*.*» (две первые части), IPv6 «2001:db8:*» (первые два блока).</summary>
public static class MaskedAddress
{
    public static string? Of(IPAddress? address)
    {
        if (address is null)
        {
            return null;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        byte[] bytes = address.GetAddressBytes();
        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => $"{bytes[0]}.{bytes[1]}.*.*",
            AddressFamily.InterNetworkV6 => $"{(bytes[0] << 8) | bytes[1]:x}:{(bytes[2] << 8) | bytes[3]:x}:*",
            _ => null,
        };
    }
}
