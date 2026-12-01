using AuthService.Contracts.Admin;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Events;
using AuthService.Domain.AuditLog;
using AuthService.Domain.Events;
using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using PlatformAuth;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.Subscriptions;

/// <summary>
/// Подписки сервисов проекта на события пользователя и доступа (14.2): список, создание, изменение, перевыпуск ключа подписи, удаление.
/// Ключ подписи (whsec_…) показывается один раз — при создании и перевыпуске; в базе он зашифрован (DataProtection). Адрес проверяется политикой
/// (<see cref="WebhookAddressPolicy"/>): https, не во внутреннюю сеть. Действия попадают в журнал (без ключа и без пути и параметров адреса).
/// Удалённая или выключенная подписка не доставляет то, что уже лежало в очереди (сообщение пропускается).
/// </summary>
public sealed class SubscriptionsHandler(
    IEventSubscriptionStore store,
    IValidator<CreateSubscriptionRequest> createValidator,
    IValidator<UpdateSubscriptionRequest> updateValidator,
    IDataProtectionProvider dataProtection,
    IOptions<EventsOptions> options,
    AdminAudit audit,
    CurrentUser caller,
    TimeProvider timeProvider)
{
    private readonly IDataProtector _protector = dataProtection.CreateProtector(WebhookOutboxHandler.SECRET_PURPOSE);
    private readonly EventsOptions _options = options.Value;

    public async Task<IReadOnlyList<SubscriptionResponse>> ListAsync(CancellationToken cancellationToken) =>
        [.. (await store.ListAsync(cancellationToken)).Select(ToResponse)];

    public static IReadOnlyList<EventTypeResponse> EventTypesList() =>
        [.. Events.EventTypes.Catalog.Select(type => new EventTypeResponse(type.Key, type.Value))];

    public async Task<Result<IssuedSubscriptionResponse, Error>> CreateAsync(CreateSubscriptionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        ValidationResult validation = await createValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return validation.ToError();
        }

        UnitResult<Error> allowed = CheckUrl(request.Url!);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        string secret = WebhookOutboxHandler.NewSecret();
        EventSubscription subscription = EventSubscription.Create(
            request.Name!.Trim(),
            request.Url!.Trim(),
            Normalize(request.EventTypes),
            request.App?.Trim(),
            _protector.Protect(secret),
            timeProvider.GetUtcNow(),
            caller.Id);
        await store.AddAsync(subscription, cancellationToken);
        await RecordAsync(AuditActions.SUBSCRIPTION_CREATED, subscription, cancellationToken);
        return new IssuedSubscriptionResponse(ToResponse(subscription), secret);
    }

    public async Task<Result<SubscriptionResponse, Error>> UpdateAsync(Guid id, UpdateSubscriptionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        ValidationResult validation = await updateValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return validation.ToError();
        }

        EventSubscription? subscription = await store.FindAsync(id, cancellationToken);
        if (subscription is null)
        {
            return SubscriptionErrors.NotFound();
        }

        UnitResult<Error> allowed = CheckUrl(request.Url!);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        subscription.Update(
            request.Name!.Trim(), request.Url!.Trim(), Normalize(request.EventTypes), request.App?.Trim(), request.Enabled!.Value, timeProvider.GetUtcNow());
        await store.SaveAsync(subscription, cancellationToken);
        await RecordAsync(AuditActions.SUBSCRIPTION_UPDATED, subscription, cancellationToken);
        return ToResponse(subscription);
    }

    /// <summary>Новый ключ подписи: старый сразу перестаёт подходить, события в очереди подписываются уже новым (подпись ставится при каждой отправке).</summary>
    public async Task<Result<IssuedSubscriptionResponse, Error>> RotateSecretAsync(Guid id, CancellationToken cancellationToken)
    {
        EventSubscription? subscription = await store.FindAsync(id, cancellationToken);
        if (subscription is null)
        {
            return SubscriptionErrors.NotFound();
        }

        string secret = WebhookOutboxHandler.NewSecret();
        subscription.RotateSecret(_protector.Protect(secret), timeProvider.GetUtcNow());
        await store.SaveAsync(subscription, cancellationToken);
        await RecordAsync(AuditActions.SUBSCRIPTION_SECRET_ROTATED, subscription, cancellationToken);
        return new IssuedSubscriptionResponse(ToResponse(subscription), secret);
    }

    public async Task<UnitResult<Error>> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        EventSubscription? subscription = await store.FindAsync(id, cancellationToken);
        if (subscription is null)
        {
            return SubscriptionErrors.NotFound();
        }

        await store.RemoveAsync(subscription, cancellationToken);
        await RecordAsync(AuditActions.SUBSCRIPTION_DELETED, subscription, cancellationToken);
        return UnitResult.Success<Error>();
    }

    private UnitResult<Error> CheckUrl(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? parsed))
        {
            return SubscriptionErrors.UrlNotAllowed("Адрес не разобрать.");
        }

        return WebhookAddressPolicy.IsUrlAllowed(parsed, _options.AllowHttp, _options.AllowPrivateAddresses, out string? reason)
            ? UnitResult.Success<Error>()
            : SubscriptionErrors.UrlNotAllowed(reason ?? "Адрес не подходит.");
    }

    private static string[] Normalize(IReadOnlyList<string>? types) =>
        [.. (types ?? []).Select(type => type.Trim()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    // В журнал — что подписано и на какой хост; путь и параметры адреса могут нести токен получателя, ключа нет.
    private Task RecordAsync(string action, EventSubscription subscription, CancellationToken cancellationToken) =>
        audit.RecordAsync(
            action,
            AuditActions.SUBSCRIPTION_OBJECT,
            subscription.Id,
            subscription.Name,
            new
            {
                host = Uri.TryCreate(subscription.Url, UriKind.Absolute, out Uri? url) ? url.Host : null,
                eventTypes = subscription.EventTypes,
                app = subscription.App,
                enabled = subscription.Enabled,
                secretVersion = subscription.SecretVersion,
            },
            cancellationToken);

    private static SubscriptionResponse ToResponse(EventSubscription subscription) =>
        new(
            subscription.Id,
            subscription.Name,
            subscription.Url,
            subscription.EventTypes,
            subscription.App,
            subscription.Enabled,
            subscription.SecretVersion,
            subscription.CreatedAt,
            subscription.LastSuccessAt,
            subscription.LastFailureAt,
            subscription.LastError);
}

public static class SubscriptionErrors
{
    public static Error NotFound() =>
        Error.NotFound("subscriptions.not_found", "Подписка не найдена.");

    public static Error UrlNotAllowed(string reason) =>
        Error.Validation("subscriptions.url_not_allowed", reason, "url");
}
