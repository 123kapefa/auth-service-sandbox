using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.Core.Abstractions;

/// <summary>
/// Уведомления человеку об изменениях в его аккаунте — письмом в оформлении проекта, а без почты — SMS (их шлёт
/// сервер входа: шаблоны писем и телефония — там).
/// </summary>
public interface IAccountNotices
{
    /// <summary>Способы входа изменились. Успех — как ушло: email, sms или none (некуда).</summary>
    Task<Result<string, Error>> SignInMethodsChangedAsync(Guid userId, SignInMethodNotice notice, CancellationToken cancellationToken);

    /// <summary>
    /// Поддержка сменила человеку номер (16.2): письмо на почту с новым номером в скрытом виде. SMS не шлётся (на новый номер — не тот адресат, прежний —
    /// уже не его). Успех — email или none (у человека нет почты).
    /// </summary>
    Task<Result<string, Error>> PhoneChangedAsync(Guid userId, string maskedPhone, CancellationToken cancellationToken);

    /// <summary>
    /// Вход с нового устройства (17.2): письмо на подтверждённую почту; SMS — только если подтверждённой почты нет совсем, номер подтверждён и дневной бюджет SMS
    /// проекта не исчерпан. Успех — email, sms, none (некуда писать) или budget (почты нет, а бюджет SMS исчерпан).
    /// </summary>
    Task<Result<string, Error>> NewDeviceAsync(Guid userId, NewDeviceNotice notice, CancellationToken cancellationToken);

    /// <summary>
    /// Человек (или тот, кто вошёл под ним) выключил уведомления о входах с новых устройств (17.2): письмо на подтверждённую почту, без неё — SMS (тем же способом и
    /// бюджетом, что уведомление о новом устройстве). Успех — email, sms, none или budget.
    /// </summary>
    Task<Result<string, Error>> NewDeviceNoticesOffAsync(Guid userId, CancellationToken cancellationToken);
}

/// <summary>Вход с нового устройства: что показать человеку в письме.</summary>
/// <param name="Device">Браузер и система («Chrome · macOS»); null — не узнали.</param>
/// <param name="At">Когда вошли.</param>
/// <param name="Place">Подсеть IP со скрытыми частями («203.0.*.*»); null — адрес неизвестен. Точный IP в уведомление не попадает.</param>
/// <param name="Link">Ссылка на страницу «Устройства» кабинета; null — адрес сервиса не известен надёжно (не задан Notifications:PublicBaseUrl, а адрес запроса не в списке разрешённых): письмо без ссылки.</param>
public sealed record NewDeviceNotice(string? Device, DateTimeOffset At, string? Place, string? Link);

/// <summary>
/// Что изменилось: способ выключен или включён (Method — какой), внешний вход отвязан (Method — провайдер) или админ
/// вернул способы по умолчанию.
/// </summary>
/// <param name="Event">disabled, enabled, unlinked или reset.</param>
/// <param name="Method">password, phone-code, email-code; у unlinked — yandex или esia; у reset — null.</param>
public sealed record SignInMethodNotice(string Event, string? Method)
{
    public const string DISABLED = "disabled";
    public const string ENABLED = "enabled";
    public const string UNLINKED = "unlinked";
    public const string RESET = "reset";
}
