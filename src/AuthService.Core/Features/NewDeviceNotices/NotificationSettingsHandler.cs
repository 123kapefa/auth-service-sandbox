using AuthService.Contracts.Me;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Admin;
using AuthService.Core.Features.Admin.UseCases.AppUserRoles;
using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.NewDeviceNotices;

/// <summary>Кто меняет настройки: id и когда вошёл (auth_time).</summary>
public sealed record NotificationSettingsActor(Guid Id, DateTimeOffset? AuthenticatedAt);

/// <summary>
/// Настройки уведомлений человека (17.2). Хранятся в атрибуте пользователя new_device_notices сервера входа (как выключенные способы входа): нет атрибута — включено.
/// Выключить можно только после недавнего входа (5 минут): украденная сессия не заглушит уведомления о входах с чужих устройств; включить — когда угодно.
/// Изменение не пишется в журнал и не рассылается подписчикам: это личная настройка, не изменение доступа.
/// </summary>
public sealed partial class NotificationSettingsHandler(
    IIdentityAdmin identityAdmin,
    IAccountNotices notices,
    IValidator<SetNotificationSettingsRequest> validator,
    IOptions<NewDeviceNoticeOptions> options,
    TimeProvider timeProvider,
    ILogger<NotificationSettingsHandler> logger)
{
    /// <summary>Сколько ждём письма о выключении: сбой или задержка почты действие не ломает.</summary>
    private static readonly TimeSpan NoticeTimeout = TimeSpan.FromSeconds(10);

    public async Task<Result<NotificationSettingsResponse, Error>> GetAsync(Guid userId, CancellationToken cancellationToken)
    {
        Result<IdentityUser, Error> user = await identityAdmin.GetUserAsync(userId, cancellationToken);
        return user.IsFailure ? user.Error : ToResponse(user.Value.NewDeviceNoticesOff);
    }

    public async Task<Result<NotificationSettingsResponse, Error>> SetAsync(
        NotificationSettingsActor actor, SetNotificationSettingsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);

        ValidationResult validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return validation.ToError();
        }

        bool enabled = request.NewDevice!.Value;
        if (!enabled && (actor.AuthenticatedAt is not { } loggedIn || timeProvider.GetUtcNow() - loggedIn > UserRolesHandler.RecentLogin))
        {
            return AdminErrors.ReauthenticationRequired();
        }

        Result<IdentityUser, Error> user = await identityAdmin.GetUserAsync(actor.Id, cancellationToken);
        if (user.IsFailure)
        {
            return user.Error;
        }

        if (user.Value.NewDeviceNoticesOff == enabled) // настройка меняется (выключено ↔ включено)
        {
            UnitResult<Error> saved = await identityAdmin.UpdateUserAsync(
                actor.Id,
                new UserChanges(null, new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    [UserAttributes.NEW_DEVICE_NOTICES] = enabled ? null : UserAttributes.NEW_DEVICE_NOTICES_OFF,
                }),
                cancellationToken);
            if (saved.IsFailure)
            {
                return saved.Error;
            }

            if (!enabled)
            {
                await TellNoticesOffAsync(actor.Id);
            }
        }

        return ToResponse(!enabled);
    }

    // Выключение уведомлений — повод для тревоги (так делает тот, кто вошёл под чужой учёткой): человеку письмо (или SMS), как у уведомления о новом устройстве.
    // Сбой отправки действие не отменяет: настройка уже сохранена.
    private async Task TellNoticesOffAsync(Guid userId)
    {
        using CancellationTokenSource timeout = new(NoticeTimeout);
        try
        {
            Result<string, Error> sent = await notices.NewDeviceNoticesOffAsync(userId, timeout.Token);
            if (sent.IsFailure)
            {
                LogNotSent(logger, userId, sent.Error.GetMessage());
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogNotSent(logger, userId, exception.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Notice about turned-off new device notices for user {UserId} was not sent: {Error}")]
    private static partial void LogNotSent(ILogger logger, Guid userId, string error);

    private NotificationSettingsResponse ToResponse(bool off) => new(!off, options.Value.Enabled);
}
