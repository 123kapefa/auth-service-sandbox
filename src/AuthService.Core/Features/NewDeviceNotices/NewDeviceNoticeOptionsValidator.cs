using Microsoft.Extensions.Options;

namespace AuthService.Core.Features.NewDeviceNotices;

/// <summary>Проверка секции Notifications при старте: число писем в сутки — от 0 (выключено) до <see cref="NewDeviceNoticeOptions.MAX_PER_DAY_LIMIT"/>; иначе сервис не запустится.</summary>
public sealed class NewDeviceNoticeOptionsValidator : IValidateOptions<NewDeviceNoticeOptions>
{
    public ValidateOptionsResult Validate(string? name, NewDeviceNoticeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.NewDeviceMaxPerDay is < 0 or > NewDeviceNoticeOptions.MAX_PER_DAY_LIMIT
            ? ValidateOptionsResult.Fail(
                $"Notifications:{nameof(NewDeviceNoticeOptions.NewDeviceMaxPerDay)} — от 0 (выключено) до {NewDeviceNoticeOptions.MAX_PER_DAY_LIMIT}, указано {options.NewDeviceMaxPerDay}.")
            : ValidateOptionsResult.Success;
    }
}
