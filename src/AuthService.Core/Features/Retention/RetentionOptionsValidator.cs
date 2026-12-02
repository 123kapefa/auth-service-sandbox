using Microsoft.Extensions.Options;

namespace AuthService.Core.Features.Retention;

/// <summary>Проверка секции Retention при старте: отрицательные и чрезмерные сроки — ошибка настройки (сервис не запускается), 0 — «не чистить».</summary>
public sealed class RetentionOptionsValidator : IValidateOptions<RetentionOptions>
{
    public ValidateOptionsResult Validate(string? name, RetentionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string> failures = [];
        Days(failures, nameof(RetentionOptions.AuditDays), options.AuditDays);
        Days(failures, nameof(RetentionOptions.LoginDeviceDays), options.LoginDeviceDays);
        Days(failures, nameof(RetentionOptions.InvitationDays), options.InvitationDays);
        Days(failures, nameof(RetentionOptions.AccountDeletionDays), options.AccountDeletionDays);
        Days(failures, nameof(RetentionOptions.AccountDeletionBlockedDays), options.AccountDeletionBlockedDays);
        // Task.Delay принимает не больше ~49 суток: больший интервал останавливал бы хост исключением.
        if (options.RunEveryMinutes > 43200)
        {
            failures.Add($"Retention:{nameof(RetentionOptions.RunEveryMinutes)} — не больше 43200 (30 суток).");
        }

        if (options.RunEverySeconds > 2592000)
        {
            failures.Add($"Retention:{nameof(RetentionOptions.RunEverySeconds)} — не больше 2592000 (30 суток).");
        }

        if (options.RunEveryMinutes < 0)
        {
            failures.Add($"Retention:{nameof(RetentionOptions.RunEveryMinutes)} не может быть отрицательным (0 — очистка выключена).");
        }

        if (options.RunEverySeconds < 0)
        {
            failures.Add($"Retention:{nameof(RetentionOptions.RunEverySeconds)} не может быть отрицательным (0 — брать RunEveryMinutes).");
        }

        if (options.BatchSize < 1)
        {
            failures.Add($"Retention:{nameof(RetentionOptions.BatchSize)} должен быть не меньше 1.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void Days(List<string> failures, string name, int days)
    {
        if (days is < 0 or > RetentionOptions.MAX_DAYS)
        {
            failures.Add($"Retention:{name} — от 0 (не чистить) до {RetentionOptions.MAX_DAYS} дней, указано {days}.");
        }
    }
}
