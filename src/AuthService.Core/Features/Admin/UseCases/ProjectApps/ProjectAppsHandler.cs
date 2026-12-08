using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using AuthService.Domain.AuditLog;
using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.ProjectApps;

/// <summary>
/// Приложения проекта из админки (16.1.2): список, создание, смена адресов возврата. Всё делает плагин Keycloak platform-apps целиком (с откатом
/// при сбое); сервис проверяет форму, пишет в журнал (кто, когда, код, название, адреса — секретов нет) и считает метрику.
/// </summary>
public sealed class ProjectAppsHandler(
    IProjectApps apps,
    IValidator<CreateProjectAppRequest> createValidator,
    IValidator<SetProjectAppWebRequest> webValidator,
    AdminAudit audit)
{
    public async Task<Result<IReadOnlyList<ProjectAppResponse>, Error>> ListAsync(CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<ProjectApp>, Error> list = await apps.ListAsync(cancellationToken);
        return list.IsSuccess ? list.Value.Select(ToResponse).ToList() : list.Error;
    }

    public async Task<Result<ProjectAppResponse, Error>> CreateAsync(CreateProjectAppRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidationResult validation = await createValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            AuthMetrics.ProjectAppResult("create", "invalid");
            return validation.ToError();
        }

        string[] urls = Normalize(request.WebUrls);
        string? role = string.IsNullOrWhiteSpace(request.DefaultRole) ? null : request.DefaultRole.Trim();
        Result<ProjectApp, Error> created = await apps.CreateAsync(new NewProjectApp(request.Code!, request.Name!.Trim(), role, urls), cancellationToken);
        if (created.IsFailure)
        {
            AuthMetrics.ProjectAppResult("create", ResultOf(created.Error));
            return created.Error;
        }

        AuthMetrics.ProjectAppResult("create", "ok");
        await audit.RecordAsync(
            AuditActions.PROJECT_APP_CREATED,
            AuditActions.APP_OBJECT,
            Guid.Empty,
            created.Value.Code,
            new { code = created.Value.Code, name = created.Value.Name, defaultRole = created.Value.DefaultRole, webUrls = created.Value.WebUrls },
            CancellationToken.None,
            created.Value.Code);
        return ToResponse(created.Value);
    }

    public async Task<Result<ProjectAppResponse, Error>> SetWebUrlsAsync(string code, SetProjectAppWebRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidationResult validation = await webValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            AuthMetrics.ProjectAppResult("web", "invalid");
            return validation.ToError();
        }

        Result<IReadOnlyList<ProjectApp>, Error> list = await apps.ListAsync(cancellationToken);
        if (list.IsFailure)
        {
            AuthMetrics.ProjectAppResult("web", ResultOf(list.Error));
            return list.Error;
        }

        ProjectApp? current = list.Value.FirstOrDefault(app => string.Equals(app.Code, code, StringComparison.Ordinal));
        if (current is null)
        {
            AuthMetrics.ProjectAppResult("web", "not_found");
            return IdentityProviderErrors.AppNotFound();
        }

        string[] urls = Normalize(request.WebUrls);
        Result<ProjectApp, Error> saved = await apps.SetWebUrlsAsync(code, urls, cancellationToken);
        if (saved.IsFailure)
        {
            AuthMetrics.ProjectAppResult("web", ResultOf(saved.Error));
            return saved.Error;
        }

        AuthMetrics.ProjectAppResult("web", "ok");
        await audit.RecordAsync(
            AuditActions.PROJECT_APP_WEB_CHANGED,
            AuditActions.APP_OBJECT,
            Guid.Empty,
            code,
            new { webUrls = new { old = current.WebUrls, @new = saved.Value.WebUrls } },
            CancellationToken.None,
            code);
        return ToResponse(saved.Value);
    }

    // Пробелы по краям срезаем, повторы убираем, порядок сохраняем.
    private static string[] Normalize(IReadOnlyList<string>? urls) =>
        [.. (urls ?? []).Select(url => url.Trim()).Where(url => url.Length > 0).Distinct(StringComparer.Ordinal)];

    private static string ResultOf(Error error) => error.Type switch
    {
        ErrorType.VALIDATION => "invalid",
        ErrorType.CONFLICT => "exists",
        ErrorType.NOT_FOUND => "not_found",
        _ => "error",
    };

    private static ProjectAppResponse ToResponse(ProjectApp app) => new(app.Code, app.Name, app.WebUrls, app.DefaultRole);
}
