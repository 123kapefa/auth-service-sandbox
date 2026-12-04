using AuthService.Core.Abstractions;
using AuthService.Core.Features.Retention;
using AuthService.Core.Features.Security;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace AuthService.Core.Features.NewDeviceNotices;

/// <summary>Вход, о котором решаем, слать ли уведомление: кто, какая сессия, с какого браузера, откуда (подсеть) и куда вести ссылку из письма.</summary>
/// <param name="Place">Подсеть IP со скрытыми частями (<see cref="MaskedAddress"/>); null — адрес неизвестен.</param>
/// <param name="Link">Ссылка на страницу «Устройства» кабинета; null — надёжного адреса нет, письмо без ссылки.</param>
public sealed record NewDeviceLogin(Guid UserId, string SessionId, string? UserAgent, string? Place, DateTimeOffset At, string? Link);

/// <summary>
/// Уведомление о входе с нового устройства (17.2). Устройство <b>новое</b>, если у человека есть более ранние входы в окне хранения устройств
/// (Retention:LoginDeviceDays; 0 — без границы), а входа с таким же отпечатком (<see cref="NewDeviceFingerprint"/>: браузер и система) среди них не было.
/// Нет входов в окне — смотрим возраст аккаунта: создан только что (Notifications:FirstLoginGraceHours, 1 час) — регистрация или первый вход, не новое; старше —
/// «дремлющий» аккаунт (окно очищено), любой вход с него новый: пустое окно само по себе первым входом не считается. Каждый вход записывает устройство до уведомления
/// (<see cref="LoginDeviceRecorder"/>), поэтому следующий вход с него уже не новый — повторно на одно устройство не пишем.
/// Дальше по порядку: выключил человек → пропуск (disabled_by_user); за сутки уже отправлено лимит → throttled; нет подтверждённой почты и номера → no_channel;
/// иначе отправка плагином сервера входа (письмо; SMS — только когда почты нет, номер есть и бюджет SMS не исчерпан). Всё — «по возможности»: любой сбой
/// уходит в метрику failed и журнал, вход не затрагивается. Ни почты, ни номера, ни точного IP в метриках и журнале нет.
/// </summary>
public sealed partial class NewDeviceNotifier(
    ILoginDeviceStore devices,
    IIdentityAdmin identityAdmin,
    IAccountNotices notices,
    IOptions<NewDeviceNoticeOptions> options,
    IOptions<RetentionOptions> retention,
    TimeProvider timeProvider,
    ILogger<NewDeviceNotifier> logger)
{
    /// <summary>Окно ограничения частоты — скользящие сутки.</summary>
    public static readonly TimeSpan ThrottleWindow = TimeSpan.FromDays(1);

    /// <summary>Итоги, которые видны в метрике (result); null у <see cref="NotifyAsync"/> — уведомление не требовалось.</summary>
    public static class Outcomes
    {
        public const string SENT = "sent";
        public const string NO_CHANNEL = "no_channel";
        public const string DISABLED_BY_USER = "disabled_by_user";
        public const string THROTTLED = "throttled";
        public const string FAILED = "failed";
    }

    /// <summary>Итог в виде значения метки метрики; null — это не новое устройство (или уведомления выключены в проекте), метрика не растёт.</summary>
    public async Task<string?> NotifyAsync(NewDeviceLogin login, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(login);
        if (!options.Value.Enabled)
        {
            return null;
        }

        string? result;
        try
        {
            result = await DecideAndSendAsync(login, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogFailed(logger, login.UserId, exception);
            result = Outcomes.FAILED;
        }

        if (result is not null)
        {
            AuthMetrics.NewDeviceNotice(result);
        }

        return result;
    }

    private async Task<string?> DecideAndSendAsync(NewDeviceLogin login, CancellationToken cancellationToken)
    {
        int windowDays = retention.Value.LoginDeviceDays;
        DateTimeOffset since = windowDays > 0 ? login.At - TimeSpan.FromDays(windowDays) : DateTimeOffset.MinValue;
        IReadOnlyList<string?> known = await devices.GetKnownUserAgentsAsync(login.UserId, since, login.SessionId, cancellationToken);
        if (known.Count > 0 && !IsNew(known, login.UserAgent))
        {
            return null;
        }

        Result<IdentityUser, Error> found = await identityAdmin.GetUserAsync(login.UserId, cancellationToken);
        if (found.IsFailure)
        {
            LogUserNotRead(logger, login.UserId, found.Error.GetMessage());
            return Outcomes.FAILED;
        }

        IdentityUser user = found.Value;
        if (known.Count == 0 && !IsDormant(user.CreatedAt, login.At, TimeSpan.FromHours(options.Value.FirstLoginGraceHours)))
        {
            return null; // аккаунт создан только что: регистрация или первый вход
        }

        if (user.NewDeviceNoticesOff)
        {
            return Outcomes.DISABLED_BY_USER;
        }

        if (await devices.CountNoticesAsync(login.UserId, login.At - ThrottleWindow, cancellationToken) >= options.Value.NewDeviceMaxPerDay)
        {
            return Outcomes.THROTTLED;
        }

        // Некуда писать (нет ни подтверждённой почты, ни номера) — запрос к серверу входа не нужен.
        if ((string.IsNullOrWhiteSpace(user.Email) || !user.EmailVerified) && string.IsNullOrWhiteSpace(user.Phone))
        {
            return Outcomes.NO_CHANNEL;
        }

        Result<string, Error> sent = await notices.NewDeviceAsync(
            login.UserId,
            new NewDeviceNotice(DeviceLabels.FromUserAgent(login.UserAgent), login.At, login.Place, login.Link),
            cancellationToken);
        if (sent.IsFailure)
        {
            LogNotSent(logger, login.UserId, sent.Error.GetMessage());
            return Outcomes.FAILED;
        }

        switch (sent.Value)
        {
            case "email" or "sms":
                await MarkSentAsync(login, cancellationToken);
                return Outcomes.SENT;
            case "none" or "budget":
                return Outcomes.NO_CHANNEL;
            default:
                LogNotSent(logger, login.UserId, sent.Value);
                return Outcomes.FAILED;
        }
    }

    /// <summary>Аккаунт «дремлющий»: создан раньше, чем за льготный срок до входа (в окне хранения устройств входов нет).</summary>
    public static bool IsDormant(DateTimeOffset createdAt, DateTimeOffset loginAt, TimeSpan grace) => loginAt - createdAt > grace;

    /// <summary>Новое ли устройство: прежние входы есть, а с таким отпечатком среди них нет.</summary>
    public static bool IsNew(IReadOnlyCollection<string?> knownUserAgents, string? userAgent)
    {
        ArgumentNullException.ThrowIfNull(knownUserAgents);
        if (knownUserAgents.Count == 0)
        {
            return false; // самый первый вход человека — регистрация, не «новое устройство»
        }

        string fingerprint = NewDeviceFingerprint.Of(userAgent);
        return !knownUserAgents.Any(known => string.Equals(NewDeviceFingerprint.Of(known), fingerprint, StringComparison.Ordinal));
    }

    private async Task MarkSentAsync(NewDeviceLogin login, CancellationToken cancellationToken)
    {
        try
        {
            await devices.MarkNoticeSentAsync(login.SessionId, timeProvider.GetUtcNow(), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogNotMarked(logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "New device notice for user {UserId} failed")]
    private static partial void LogFailed(ILogger logger, Guid userId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "New device notice for user {UserId}: user was not read: {Error}")]
    private static partial void LogUserNotRead(ILogger logger, Guid userId, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "New device notice for user {UserId} was not sent: {Error}")]
    private static partial void LogNotSent(ILogger logger, Guid userId, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "New device notice was sent but not marked (the daily limit may be exceeded)")]
    private static partial void LogNotMarked(ILogger logger, Exception exception);
}
