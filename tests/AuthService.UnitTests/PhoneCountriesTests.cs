using System.Text.RegularExpressions;
using AuthService.Core.Features.Admin.UseCases.UserPhone;
using Xunit;

namespace AuthService.UnitTests;

/// <summary>
/// Таблица стран поля номера заведена трижды: в сервисе (<see cref="PhoneCountries"/>), в плагине Keycloak (PhoneCountries.java) и в теме входа
/// (login-theme/src/login/lib/countries.ts). Копии обязаны совпасть: тест читает исходники двух других и сверяет с этой, а ещё держит общий «отпечаток» —
/// ту же строку, что и тесты плагина и темы.
/// </summary>
public sealed partial class PhoneCountriesTests
{
    private const string PLUGIN = "infra/keycloak/providers/code-login/src/main/java/platform/keycloak/auth/PhoneCountries.java";
    private const string THEME = "login-theme/src/login/lib/countries.ts";

    // Та же строка — в PhoneCountriesTest.java плагина и countries.test.ts темы.
    private const string FINGERPRINT =
        "RU|Россия|7|10-10|(###) ###-##-##|trunk;BY|Беларусь|375|9-9|(##) ###-##-##|-;"
        + "KZ|Казахстан|7|10-10|(###) ###-##-##|trunk;UA|Украина|380|9-9|(##) ###-##-##|-;"
        + "AM|Армения|374|8-8|(##) ###-###|-;UZ|Узбекистан|998|9-9|(##) ###-##-##|-;"
        + "GE|Грузия|995|9-9|(###) ##-##-##|-;AZ|Азербайджан|994|9-9|(##) ###-##-##|-;"
        + "KG|Киргизия|996|9-9|(###) ###-###|-;MD|Молдова|373|8-8|(##) ###-###|-;"
        + "TR|Турция|90|10-10|(###) ###-##-##|-;AE|ОАЭ|971|9-9|(##) ###-####|-;"
        + "DE|Германия|49|10-11|(###) ####-####|-;US|США|1|10-10|(###) ###-####|-";

    [Fact]
    public void Table_MatchesTheOtherCopies_ByFingerprint()
    {
        Assert.Equal(FINGERPRINT, PhoneCountries.Fingerprint());
    }

    [Theory]
    [InlineData(PLUGIN)]
    [InlineData(THEME)]
    public void Table_MatchesSourceOfOtherCopy(string path)
    {
        string source = File.ReadAllText(Path.Combine(RepositoryRoot(), path));

        string[] copy = [.. Rows().Matches(source).Select(Row)];

        Assert.Equal(PhoneCountries.Fingerprint().Split(';'), copy);
    }

    [Theory]
    [InlineData("79990000001", true)]
    [InlineData("7999000000", false)]
    [InlineData("799900000012", false)]
    [InlineData("375291234567", true)]
    [InlineData("37529123456", false)]
    [InlineData("4915112345678", true)]
    [InlineData("49151123456", false)]
    [InlineData("442079460958", true)]
    public void LengthFits_ByCountry_UnknownCountryPasses(string digits, bool fits)
    {
        Assert.Equal(fits, PhoneCountries.LengthFits(digits));
    }

    [Fact]
    public void IsKnown_ExactIsoOnly()
    {
        Assert.True(PhoneCountries.IsKnown("BY"));
        Assert.False(PhoneCountries.IsKnown("by"));
        Assert.False(PhoneCountries.IsKnown("XX"));
        Assert.False(PhoneCountries.IsKnown(null));
    }

    [Theory]
    [InlineData("79990000001", "7", true)]
    [InlineData("375291234567", "7", false)]
    [InlineData("375291234567", "7,375", true)]
    [InlineData("375291234567", "37", true)]
    public void CodeCountryAllowed_ByStartOfNumber(string login, string codes, bool allowed)
    {
        Assert.Equal(allowed, PhoneCountries.CodeCountryAllowed(login, codes.Split(',')));
    }

    private static string Row(Match match)
    {
        string trunk = match.Groups["trunk"].Value == "true" ? "trunk" : "-";
        return string.Join('|', match.Groups["iso"].Value, match.Groups["name"].Value, match.Groups["dial"].Value, $"{match.Groups["min"].Value}-{match.Groups["max"].Value}", match.Groups["mask"].Value, trunk);
    }

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AuthService.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Корень репозитория (AuthService.slnx) не найден.");
    }

    // Строка таблицы и в Java («new Country("RU", …, true)»), и в TS («country("RU", …, true)»): ISO, название, код, длины, маска, ведущая 7/8 (в TS без — false).
    [GeneratedRegex(
        "\"(?<iso>[A-Z]{2})\",\\s*\"(?<name>[^\"]+)\",\\s*\"(?<dial>\\d+)\",\\s*(?<min>\\d+),\\s*(?<max>\\d+),\\s*\"(?<mask>[^\"]+)\"(?:,\\s*(?<trunk>true|false))?",
        RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 2000)]
    private static partial Regex Rows();
}
