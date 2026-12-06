using Microsoft.Extensions.Options;

namespace AuthService.Core.Features.FirstSetup;

/// <summary>Проверка секции FirstSetup при старте: срок кода — от часа до суток × 7, попыток — от 3 до 100, иначе сервис не запускается.</summary>
public sealed class FirstSetupOptionsValidator : IValidateOptions<FirstSetupOptions>
{
    public ValidateOptionsResult Validate(string? name, FirstSetupOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string> failures = [];
        if (options.CodeLifetimeHours is < 1 or > 168)
        {
            failures.Add("FirstSetup:CodeLifetimeHours — от 1 до 168 часов.");
        }

        if (options.MaxAttempts is < 3 or > 100)
        {
            failures.Add("FirstSetup:MaxAttempts — от 3 до 100.");
        }

        if (options.RetryEverySeconds is < 1 or > 600)
        {
            failures.Add("FirstSetup:RetryEverySeconds — от 1 до 600.");
        }

        if (options.MaxStartupAttempts is < 1 or > 1000)
        {
            failures.Add("FirstSetup:MaxStartupAttempts — от 1 до 1000.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
