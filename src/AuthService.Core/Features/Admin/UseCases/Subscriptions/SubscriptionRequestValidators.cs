using AuthService.Contracts.Admin;
using AuthService.Core.Features.Events;
using AuthService.Domain.Events;
using FluentValidation;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.Admin.UseCases.Subscriptions;

/// <summary>Название и адрес обязательны, типы событий — из списка, приложение — не длиннее clientId. Допустимость адреса по сети проверяет handler (нужны настройки).</summary>
public sealed class CreateSubscriptionRequestValidator : AbstractValidator<CreateSubscriptionRequest>
{
    public CreateSubscriptionRequestValidator()
    {
        RuleFor(request => request.Name).NotEmpty().WithError(GeneralErrors.ValueIsRequired("name"));
        RuleFor(request => request.Name).MaximumLength(EventSubscription.MAX_NAME_LENGTH)
            .WithError(GeneralErrors.LengthIsInvalid("name", max: EventSubscription.MAX_NAME_LENGTH));
        RuleFor(request => request.Url).NotEmpty().WithError(GeneralErrors.ValueIsRequired("url"));
        RuleFor(request => request.Url).MaximumLength(EventSubscription.MAX_URL_LENGTH)
            .WithError(GeneralErrors.LengthIsInvalid("url", max: EventSubscription.MAX_URL_LENGTH));
        RuleFor(request => request.App).MaximumLength(EventSubscription.MAX_APP_LENGTH)
            .WithError(GeneralErrors.LengthIsInvalid("app", max: EventSubscription.MAX_APP_LENGTH));
        RuleForEach(request => request.EventTypes).Must(type => type is not null && Features.Events.EventTypes.IsKnown(type))
            .WithError(GeneralErrors.ValueIsInvalid("eventTypes"));
    }
}

/// <summary>То же для изменения; enabled обязателен.</summary>
public sealed class UpdateSubscriptionRequestValidator : AbstractValidator<UpdateSubscriptionRequest>
{
    public UpdateSubscriptionRequestValidator()
    {
        RuleFor(request => request.Name).NotEmpty().WithError(GeneralErrors.ValueIsRequired("name"));
        RuleFor(request => request.Name).MaximumLength(EventSubscription.MAX_NAME_LENGTH)
            .WithError(GeneralErrors.LengthIsInvalid("name", max: EventSubscription.MAX_NAME_LENGTH));
        RuleFor(request => request.Url).NotEmpty().WithError(GeneralErrors.ValueIsRequired("url"));
        RuleFor(request => request.Url).MaximumLength(EventSubscription.MAX_URL_LENGTH)
            .WithError(GeneralErrors.LengthIsInvalid("url", max: EventSubscription.MAX_URL_LENGTH));
        RuleFor(request => request.App).MaximumLength(EventSubscription.MAX_APP_LENGTH)
            .WithError(GeneralErrors.LengthIsInvalid("app", max: EventSubscription.MAX_APP_LENGTH));
        RuleFor(request => request.Enabled).NotNull().WithError(GeneralErrors.ValueIsRequired("enabled"));
        RuleForEach(request => request.EventTypes).Must(type => type is not null && Features.Events.EventTypes.IsKnown(type))
            .WithError(GeneralErrors.ValueIsInvalid("eventTypes"));
    }
}
