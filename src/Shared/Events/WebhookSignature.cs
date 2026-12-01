using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace AuthService.Events;

/// <summary>Итог проверки подписи.</summary>
public enum SignatureResult
{
    Valid,
    Missing,
    Invalid,
    Expired,
}

/// <summary>
/// Подпись вебхука сервиса входа: <c>X-Auth-Signature: v1=hex(HMAC-SHA256(ключ, "{X-Auth-Timestamp}.{тело}"))</c>. Время — секунды Unix момента отправки.
/// </summary>
public static class WebhookSignature
{
    private const string PREFIX = "v1=";

    /// <summary>Подпись тела (то же, что считает сервис).</summary>
    public static string Sign(string secret, long timestamp, string body)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(body);
        byte[] hash = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes(timestamp.ToString(CultureInfo.InvariantCulture) + "." + body));
        return PREFIX + Convert.ToHexStringLower(hash);
    }

    /// <summary>Проверить подпись любым из ключей и свежесть времени. Сравнение не зависит от того, на каком байте подпись разошлась.</summary>
    public static SignatureResult Verify(
        IEnumerable<string> secrets, string? timestampHeader, string? signatureHeader, string body, DateTimeOffset now, TimeSpan tolerance)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(body);

        if (string.IsNullOrWhiteSpace(signatureHeader) || string.IsNullOrWhiteSpace(timestampHeader))
        {
            return SignatureResult.Missing;
        }

        if (!long.TryParse(timestampHeader, NumberStyles.None, CultureInfo.InvariantCulture, out long timestamp))
        {
            return SignatureResult.Invalid;
        }

        // Сначала подпись, потом свежесть: запрос без верной подписи не должен узнавать, «просрочен» он или нет.
        bool matches = false;
        string[] candidates = signatureHeader.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string secret in secrets.Where(secret => !string.IsNullOrEmpty(secret)))
        {
            byte[] expected = Encoding.ASCII.GetBytes(Sign(secret, timestamp, body));
            foreach (string candidate in candidates)
            {
                // Без раннего выхода: время проверки не зависит от того, какой ключ и какая подпись подошли.
                matches |= CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(candidate));
            }
        }

        if (!matches)
        {
            return SignatureResult.Invalid;
        }

        long age = Math.Abs(now.ToUnixTimeSeconds() - timestamp);
        return age > tolerance.TotalSeconds ? SignatureResult.Expired : SignatureResult.Valid;
    }
}
