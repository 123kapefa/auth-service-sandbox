namespace AuthService.Core.Features.Admin.UseCases.UserPhone;

/// <summary>
/// Таблица стран поля номера — одна из трёх копий (плагин Keycloak: PhoneCountries.java, тема входа: lib/countries.ts); <see cref="Fingerprint"/>
/// одинаков во всех трёх, это проверяют их тесты. Здесь нужна, чтобы проверить страну по умолчанию и длину номера при смене.
/// </summary>
public static class PhoneCountries
{
    /// <summary>Страна таблицы: ISO, название по-русски, код набора без «+», длина национальной части (от и до), маска («#» — цифра), отбрасывать ли ведущие 7 и 8.</summary>
    public sealed record Country(string Iso, string Name, string Dial, int Min, int Max, string Mask, bool Trunk);

    /// <summary>Страна по умолчанию, пока проект не выбрал другую.</summary>
    public const string DEFAULT_ISO = "RU";

    public static IReadOnlyList<Country> All { get; } =
    [
        new("RU", "Россия", "7", 10, 10, "(###) ###-##-##", true),
        new("BY", "Беларусь", "375", 9, 9, "(##) ###-##-##", false),
        new("KZ", "Казахстан", "7", 10, 10, "(###) ###-##-##", true),
        new("UA", "Украина", "380", 9, 9, "(##) ###-##-##", false),
        new("AM", "Армения", "374", 8, 8, "(##) ###-###", false),
        new("UZ", "Узбекистан", "998", 9, 9, "(##) ###-##-##", false),
        new("GE", "Грузия", "995", 9, 9, "(###) ##-##-##", false),
        new("AZ", "Азербайджан", "994", 9, 9, "(##) ###-##-##", false),
        new("KG", "Киргизия", "996", 9, 9, "(###) ###-###", false),
        new("MD", "Молдова", "373", 8, 8, "(##) ###-###", false),
        new("TR", "Турция", "90", 10, 10, "(###) ###-##-##", false),
        new("AE", "ОАЭ", "971", 9, 9, "(##) ###-####", false),
        new("DE", "Германия", "49", 10, 11, "(###) ####-####", false),
        new("US", "США", "1", 10, 10, "(###) ###-####", false),
    ];

    public static bool IsKnown(string? iso) => All.Any(country => string.Equals(country.Iso, iso, StringComparison.Ordinal));

    /// <summary>Страна номера по началу цифр (коды набора не начинаются друг с друга; у «7» — первая, Россия) или null.</summary>
    public static Country? ByNumber(string digits) =>
        All.FirstOrDefault(country => digits.StartsWith(country.Dial, StringComparison.Ordinal));

    /// <summary>
    /// Длина национальной части подходит стране номера. Номер страны вне таблицы здесь не проверяется (общие границы E.164 держит
    /// <see cref="PhoneNumbers"/>): входить по таким номерам можно и сейчас.
    /// </summary>
    public static bool LengthFits(string digits)
    {
        Country? country = ByNumber(digits);
        if (country is null)
        {
            return true;
        }

        int national = digits.Length - country.Dial.Length;
        return national >= country.Min && national <= country.Max;
    }

    /// <summary>Номер из страны, куда проект отправляет коды (список кодов стран проекта): как CodeLimits.countryAllowed плагина — начало номера.</summary>
    public static bool CodeCountryAllowed(string login, IEnumerable<string> codeCountries) =>
        codeCountries.Any(code => login.StartsWith(code, StringComparison.Ordinal));

    /// <summary>Вся таблица одной строкой: сверяется тестами трёх копий.</summary>
    public static string Fingerprint() =>
        string.Join(
            ';',
            All.Select(country => string.Join(
                '|',
                country.Iso,
                country.Name,
                country.Dial,
                $"{country.Min}-{country.Max}",
                country.Mask,
                country.Trunk ? "trunk" : "-")));
}
