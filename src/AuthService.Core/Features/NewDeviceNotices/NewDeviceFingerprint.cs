using AuthService.Core.Features.Security;

namespace AuthService.Core.Features.NewDeviceNotices;

/// <summary>
/// Отпечаток устройства для «новое или нет» (17.2): браузер и система из User-Agent (<see cref="DeviceLabels"/>: «Chrome · macOS»). Версии браузера в
/// отпечаток не входят — обновление не делает устройство новым. Не узнали ни браузер, ни систему — сам User-Agent целиком (без учёта регистра); пустой
/// User-Agent — пустой отпечаток. IP в отпечаток не входит: у мобильных и домашних сетей он меняется постоянно, письма шли бы на каждый вход.
/// </summary>
public static class NewDeviceFingerprint
{
    public static string Of(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return string.Empty;
        }

        return DeviceLabels.FromUserAgent(userAgent) ?? userAgent.Trim().ToLowerInvariant();
    }
}
