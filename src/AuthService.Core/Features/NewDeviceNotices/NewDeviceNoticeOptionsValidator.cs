using Microsoft.Extensions.Options;

namespace AuthService.Core.Features.NewDeviceNotices;

/// <summary>
/// Проверка секции Notifications при старте: число писем в сутки — от 0 (выключено) до <see cref="NewDeviceNoticeOptions.MAX_PER_DAY_LIMIT"/>; льготные часы нового
/// аккаунта — от 0 до года; публичный адрес — пусто или origin с https (http — только localhost) без логина, пути и пробелов; иначе сервис не запустится.
/// </summary>
public sealed class NewDeviceNoticeOptionsValidator : IValidateOptions<NewDeviceNoticeOptions>
{
    public ValidateOptionsResult Validate(string? name, NewDeviceNoticeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string> failures = [];
        if (options.NewDeviceMaxPerDay is < 0 or > NewDeviceNoticeOptions.MAX_PER_DAY_LIMIT)
        {
            failures.Add(
                $"Notifications:{nameof(NewDeviceNoticeOptions.NewDeviceMaxPerDay)} — от 0 (выключено) до {NewDeviceNoticeOptions.MAX_PER_DAY_LIMIT}, указано {options.NewDeviceMaxPerDay}.");
        }

        if (options.FirstLoginGraceHours is < 0 or > NewDeviceNoticeOptions.MAX_FIRST_LOGIN_GRACE_HOURS)
        {
            failures.Add(
                $"Notifications:{nameof(NewDeviceNoticeOptions.FirstLoginGraceHours)} — от 0 до {NewDeviceNoticeOptions.MAX_FIRST_LOGIN_GRACE_HOURS}, указано {options.FirstLoginGraceHours}.");
        }

        if (!string.IsNullOrWhiteSpace(options.PublicBaseUrl) && !IsValidOrigin(options.PublicBaseUrl))
        {
            failures.Add(
                $"Notifications:{nameof(NewDeviceNoticeOptions.PublicBaseUrl)} — адрес вида https://id.example.com (без логина, пути и пробелов; http только для localhost).");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    /// <summary>Origin: абсолютный адрес https (или http для localhost), без логина, пути, запроса и пробелов.</summary>
    public static bool IsValidOrigin(string value)
    {
        if (value.Any(char.IsWhiteSpace) || !Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || !string.Equals(uri.AbsolutePath, "/", StringComparison.Ordinal))
        {
            return false;
        }

        return string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)
            || (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal) && uri.IsLoopback);
    }
}
