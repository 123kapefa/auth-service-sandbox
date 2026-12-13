using Microsoft.Extensions.Options;

namespace AuthService.Core.Features.Installation;

/// <summary>
/// Проверка секции Installation при старте: роль — Project или Staff; у проекта код из латиницы, цифр и дефисов (как realm), название и адрес
/// (https, а для проверок на стенде — http); коды не повторяются. Ошибка — сервис не запускается, а не показывает людям битую ссылку.
/// </summary>
public sealed class InstallationOptionsValidator : IValidateOptions<InstallationOptions>
{
    public ValidateOptionsResult Validate(string? name, InstallationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string> failures = [];
        if (options.Role is not (InstallationOptions.ROLE_PROJECT or InstallationOptions.ROLE_STAFF))
        {
            failures.Add("Installation:Role — Project или Staff.");
        }

        if (options.IsStaff && options.StaffLogin)
        {
            failures.Add("Installation:StaffLogin задаётся только для Installation:Role=Project (во входе сотрудников своего входа через staff нет).");
        }

        if (!options.IsStaff && !options.StaffLogin)
        {
            if (options.Projects.Count > 0)
            {
                failures.Add("Installation:Projects задаётся только для входа сотрудников (Role=Staff) и проекта со входом сотрудников (StaffLogin=true).");
            }

            return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
        }

        HashSet<string> codes = new(StringComparer.Ordinal);
        for (int index = 0; index < options.Projects.Count; index++)
        {
            InstallationProject project = options.Projects[index];
            string at = $"Installation:Projects:{index}";
            if (!IsCode(project.Code))
            {
                failures.Add($"{at}:Code — латиница, цифры и дефис, до 64 знаков.");
            }
            else if (!codes.Add(project.Code))
            {
                failures.Add($"{at}:Code — «{project.Code}» повторяется.");
            }

            if (string.IsNullOrWhiteSpace(project.Name) || project.Name.Length > 200)
            {
                failures.Add($"{at}:Name — от 1 до 200 знаков.");
            }

            if (!Uri.TryCreate(project.Url, UriKind.Absolute, out Uri? uri)
                || uri.Scheme is not ("https" or "http")
                || !string.IsNullOrEmpty(uri.UserInfo))
            {
                failures.Add($"{at}:Url — полный адрес http(s) без логина и пароля.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static bool IsCode(string code) =>
        !string.IsNullOrEmpty(code) && code.Length <= 64 && code.All(symbol => symbol is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_');
}
