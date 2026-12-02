namespace AuthService.Core.Features.Admin.UseCases.UserPhone;

/// <summary>
/// Номер телефона к виду логина: только цифры, без «+» (79990000001) — те же правила, что у плагина Keycloak (PhoneNormalizer): так номер, введённый
/// в админке, совпадает с тем, что человек ввёл бы сам. 8XXXXXXXXXX → 7XXXXXXXXXX, 10 цифр → 7 + номер; от 10 до 15 цифр (E.164).
/// </summary>
public static class PhoneNumbers
{
    private const int MIN_DIGITS = 10;
    private const int MAX_DIGITS = 15;

    /// <summary>Номер в виде логина (цифры) или false, если это не номер (буквы, слишком короткий или длинный).</summary>
    public static bool TryToLogin(string? input, out string login)
    {
        login = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        // Похоже на номер: цифры, «+», пробелы, скобки, дефисы — и ничего больше.
        if (!input.Trim().All(symbol => char.IsAsciiDigit(symbol) || symbol is '+' or '(' or ')' or '-' || char.IsWhiteSpace(symbol)))
        {
            return false;
        }

        string digits = new([.. input.Where(char.IsAsciiDigit)]);
        if (digits.Length == 11 && digits[0] == '8')
        {
            digits = "7" + digits[1..];
        }
        else if (digits.Length == 10)
        {
            digits = "7" + digits;
        }

        if (digits.Length is < MIN_DIGITS or > MAX_DIGITS)
        {
            return false;
        }

        login = digits;
        return true;
    }

    /// <summary>Номер для показа и атрибута phone: «+» и цифры логина.</summary>
    public static string ToE164(string login) => "+" + login;

    /// <summary>
    /// Номер, как он лежит у человека, — цифрами: из атрибута phone (с «+») или из логина-номера (10–15 цифр); нет номера — null. Как AccountNotices.phone плагина.
    /// </summary>
    public static string? CurrentLogin(string? phone, string username)
    {
        if (TryToLogin(phone, out string fromAttribute))
        {
            return fromAttribute;
        }

        return IsPhoneLogin(username) ? username : null;
    }

    /// <summary>Логин — номер (10–15 цифр): вход по телефону; у входа по почте логин — адрес.</summary>
    public static bool IsPhoneLogin(string username) => username.Length is >= MIN_DIGITS and <= MAX_DIGITS && username.All(char.IsAsciiDigit);

    /// <summary>
    /// Номер со скрытыми цифрами — для письма и всего, что может попасть в логи: «+7 *** ***-**-01» (у российского; у остальных «+*** ***-**-01»). Как CodeTarget.masked плагина.
    /// </summary>
    public static string Mask(string login)
    {
        string country = login.Length == 11 && login[0] == '7' ? "7 " : string.Empty;
        return "+" + country + "*** ***-**-" + login[^2..];
    }
}
