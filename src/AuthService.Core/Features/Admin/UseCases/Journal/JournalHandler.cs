using System.Text.Json;
using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using AuthService.Domain.AuditLog;
using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.Journal;

/// <summary>Журнал: действия сотрудников (своя таблица) и входы (события Keycloak).</summary>
public sealed class JournalHandler(
    IAuditLog auditLog,
    IIdentityAdmin identityAdmin,
    IValidator<AuditRequest> auditValidator,
    IValidator<LoginEventsRequest> eventsValidator)
{
    // Входы и выходы плюс события обязательных действий: из них журнал оставляет только согласие на обработку данных.
    private static readonly string[] _journalTypes = [.. LoginEventTypes.All, LoginEventTypes.CUSTOM_REQUIRED_ACTION, LoginEventTypes.CUSTOM_REQUIRED_ACTION_ERROR];

    public async Task<Result<AuditPageResponse, Error>> GetAuditAsync(AuditRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        ValidationResult validation = await auditValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return validation.ToError();
        }

        int page = request.Page ?? 1;
        int pageSize = request.PageSize ?? JournalPaging.DEFAULT_PAGE_SIZE;
        AuditPage found = await auditLog.SearchAsync(
            new AuditQuery(request.ObjectId, request.ActorId, request.Action, request.From, request.To, page, pageSize, request.App),
            cancellationToken);

        return new AuditPageResponse([.. found.Items.Select(ToResponse)], page, pageSize, found.HasMore);
    }

    public async Task<Result<LoginEventsResponse, Error>> GetLoginEventsAsync(LoginEventsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        ValidationResult validation = await eventsValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return validation.ToError();
        }

        int page = request.Page ?? 1;
        int pageSize = request.PageSize ?? JournalPaging.DEFAULT_PAGE_SIZE;
        Result<IReadOnlyList<LoginEvent>, Error> events = await identityAdmin.GetLoginEventsAsync(
            request.UserId, _journalTypes, (page - 1) * pageSize, pageSize + 1, cancellationToken);
        if (events.IsFailure)
        {
            return events.Error;
        }

        LoginEventResponse[] items =
        [
            .. events.Value.Take(pageSize)
                .Select(found => new LoginEventResponse(
                    found.Time, found.Type, found.UserId, found.Username, found.IpAddress, found.ClientId, found.Error, Describe(found))),
        ];
        return new LoginEventsResponse(items, page, pageSize, events.Value.Count > pageSize);
    }

    private static bool IsActionEvent(LoginEvent found) =>
        string.Equals(found.Type, LoginEventTypes.CUSTOM_REQUIRED_ACTION, StringComparison.Ordinal)
        || string.Equals(found.Type, LoginEventTypes.CUSTOM_REQUIRED_ACTION_ERROR, StringComparison.Ordinal);

    // Согласие: деталь custom_required_action=platform-consent (успех) или consent_declined (отказ — событие-ошибка).
    private static bool IsConsent(LoginEvent found) =>
        found.Details is not null
        && (found.Details.ContainsKey(ConsentRules.DETAIL_DECLINED)
            || (found.Details.TryGetValue(ConsentRules.DETAIL_ACTION, out string? action)
                && string.Equals(action, ConsentRules.ACTION, StringComparison.Ordinal)));

    // Подпись только у согласия: дал (версия из события) или отказался.
    private static string? Describe(LoginEvent found)
    {
        if (!IsActionEvent(found))
        {
            return null;
        }

        // Другие обязательные действия входа (смена номера, предложение ключа доступа) — без подробностей. Скрывать их нельзя: страница журнала
        // режется по сырому списку событий, и скрытые события давали бы короткие или пустые страницы.
        if (!IsConsent(found))
        {
            return "Действие при входе";
        }

        if (found.Details!.ContainsKey(ConsentRules.DETAIL_DECLINED))
        {
            return "Отказ от согласия";
        }

        return found.Details.TryGetValue(ConsentRules.DETAIL_VERSION, out string? version) && !string.IsNullOrWhiteSpace(version)
            ? $"Согласие на обработку данных (версия {version})"
            : "Согласие на обработку данных";
    }

    private static AuditEntryResponse ToResponse(AuditEntry entry)
    {
        using JsonDocument changes = JsonDocument.Parse(entry.Changes);
        return new AuditEntryResponse(
            entry.Id,
            entry.OccurredAt,
            entry.Action,
            entry.ObjectType,
            entry.ObjectId,
            entry.ObjectName,
            changes.RootElement.Clone(),
            entry.ActorId,
            entry.ActorName,
            entry.ActorRole,
            entry.CorrelationId,
            entry.App);
    }
}
