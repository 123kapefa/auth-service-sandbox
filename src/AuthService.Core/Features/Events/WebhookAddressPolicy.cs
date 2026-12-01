using System.Net;
using System.Net.Sockets;

namespace AuthService.Core.Features.Events;

/// <summary>
/// Куда сервису можно слать вебхуки (14.2). Адрес вводит администратор проекта, а запрос идёт изнутри сети сервиса: без проверки подписка превратилась бы
/// в способ добраться до того, что снаружи недоступно (метаданные облака 169.254.169.254, Keycloak, база, Redis). Поэтому: только https (http — по настройке
/// стенда), без логина и пароля в адресе, и IP-адрес получателя не из внутренних сетей. IP проверяется в момент соединения (<see cref="WebhookSender"/>),
/// а не по имени заранее: так имя, которое позже начинает указывать внутрь сети (DNS rebinding), не пройдёт.
/// </summary>
public static class WebhookAddressPolicy
{
    /// <summary>Адрес подписки допустим по виду: схема, без userinfo и якоря; адрес-литерал IP — ещё и по сети.</summary>
    public static bool IsUrlAllowed(Uri url, bool allowHttp, bool allowPrivateAddresses, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(url);

        bool https = url.IsAbsoluteUri && string.Equals(url.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal);
        bool http = url.IsAbsoluteUri && allowHttp && string.Equals(url.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal);
        if (!(https || http))
        {
            reason = allowHttp ? "Адрес должен быть http или https." : "Адрес должен начинаться с https://.";
            return false;
        }

        if (!string.IsNullOrEmpty(url.UserInfo))
        {
            reason = "В адресе не должно быть логина и пароля: подпись события уже защищает запрос.";
            return false;
        }

        if (!string.IsNullOrEmpty(url.Fragment))
        {
            reason = "В адресе не должно быть якоря (#…).";
            return false;
        }

        if (url.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6
            && IPAddress.TryParse(url.IdnHost, out IPAddress? literal)
            && !IsAddressAllowed(literal, allowPrivateAddresses))
        {
            reason = "Адрес указывает во внутреннюю сеть.";
            return false;
        }

        reason = null;
        return true;
    }

    /// <summary>IP получателя допустим: публичный. Внутренние, служебные и «не-адреса» отклоняются; IPv4 в обёртке IPv6 проверяется как IPv4.</summary>
    public static bool IsAddressAllowed(IPAddress address, bool allowPrivateAddresses)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        // Неопределённый адрес и широковещательные не годятся никому: даже при разрешённых внутренних сетях это не получатель.
        if (IPAddress.Any.Equals(address) || IPAddress.IPv6Any.Equals(address) || IPAddress.Broadcast.Equals(address) || IsMulticast(address))
        {
            return false;
        }

        // Адреса канала связи (169.254.0.0/16, fe80::/10) закрыты всегда: там живут метаданные облака с ключами доступа, получателем вебхуков они быть не могут.
        if (IsLinkLocal(address))
        {
            return false;
        }

        return allowPrivateAddresses || !IsInternal(address);
    }

    private static bool IsLinkLocal(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.GetAddressBytes() is [169, 254, ..];
        }

        // NAT64 (64:ff9b::/96) и 6to4 (2002::/16) несут IPv4 внутри: метаданные облака 169.254.x.x не должны пройти через них.
        byte[] v6 = address.GetAddressBytes();
        return address.IsIPv6LinkLocal
            || (v6[0] == 0x00 && v6[1] == 0x64 && v6[2] == 0xFF && v6[3] == 0x9B && v6[12] == 169 && v6[13] == 254)
            || (v6[0] == 0x20 && v6[1] == 0x02 && v6[2] == 169 && v6[3] == 254);
    }

    private static bool IsMulticast(IPAddress address) =>
        address.AddressFamily switch
        {
            AddressFamily.InterNetwork => (address.GetAddressBytes()[0] & 0xF0) == 0xE0,
            AddressFamily.InterNetworkV6 => address.IsIPv6Multicast,
            _ => true,
        };

    private static bool IsInternal(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            byte[] v6 = address.GetAddressBytes();
            return address.IsIPv6LinkLocal
                || address.IsIPv6SiteLocal
                || address.IsIPv6UniqueLocal
                || address.IsIPv6Teredo
                || (v6[0] == 0x20 && v6[1] == 0x02) // 6to4: внутри может быть любой IPv4
                || (v6[0] == 0x01 && v6[1] == 0x00 && v6[2] == 0 && v6[3] == 0 && v6[4] == 0 && v6[5] == 0 && v6[6] == 0 && v6[7] == 0) // 100::/64 — блэкхол
                || (v6[0] == 0x00 && v6[1] == 0x64 && v6[2] == 0xFF && v6[3] == 0x9B); // 64:ff9b::/96 — NAT64: за ним любой IPv4
        }

        byte[] bytes = address.GetAddressBytes();
        return bytes[0] switch
        {
            0 or 10 or 127 => true, // «этот» хост, частная сеть, loopback
            100 => bytes[1] is >= 64 and <= 127, // 100.64.0.0/10 — общая NAT-сеть операторов
            169 => bytes[1] == 254, // link-local, в том числе метаданные облака
            172 => bytes[1] is >= 16 and <= 31,
            192 => (bytes[1] == 168) || (bytes[1] == 0 && bytes[2] is 0 or 2) || (bytes[1] == 88 && bytes[2] == 99), // частная, 192.0.0.0/24, 192.0.2.0/24, 6to4-relay
            198 => bytes[1] is 18 or 19 || (bytes[1] == 51 && bytes[2] == 100), // тестовые сети
            203 => bytes[1] == 0 && bytes[2] == 113, // документация
            >= 240 => true, // зарезервировано
            _ => false,
        };
    }
}
