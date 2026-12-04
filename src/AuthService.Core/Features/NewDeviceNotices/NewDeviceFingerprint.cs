using System.Text.RegularExpressions;
using AuthService.Core.Features.Security;

namespace AuthService.Core.Features.NewDeviceNotices;

/// <summary>
/// Отпечаток устройства для «новое или нет» (17.2): браузер и система из User-Agent (<see cref="DeviceLabels"/>: «Chrome · macOS»). Версии браузера в
/// отпечаток не входят — обновление не делает устройство новым. Не узнали ни браузер, ни систему — сам User-Agent целиком (без учёта регистра), но без цифр версий
/// (последовательности цифр и точек заменены на «#»: curl/8.5.0 и curl/8.6.1 — одно устройство); пустой User-Agent — пустой отпечаток. IP в отпечаток не входит:
/// у мобильных и домашних сетей он меняется постоянно, письма шли бы на каждый вход.
/// </summary>
public static partial class NewDeviceFingerprint
{
    public static string Of(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return string.Empty;
        }

        return DeviceLabels.FromUserAgent(userAgent) ?? Versions().Replace(userAgent.Trim().ToLowerInvariant(), "#");
    }

    [GeneratedRegex("[0-9][0-9.]*", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Versions();
}
