namespace AuthService.Contracts.Admin;

/// <summary>
/// Ответ действия поддержки «Сменить номер» (PUT /auth/admin/users/{id}/phone): карточка после смены и честный итог побочных шагов — смена уже сделана,
/// даже если письмо не ушло или сессии не завершились.
/// </summary>
/// <param name="User">Карточка пользователя после смены.</param>
/// <param name="Notice">Письмо человеку: email — отправлено на почту; no_email — слать некуда (нет подтверждённой почты); failed — отправить не удалось.</param>
/// <param name="SessionsEnded">false — сессии человека завершить не удалось: старые сессии и токены ещё живы, повторить можно действием «Выйти везде».</param>
public sealed record ChangePhoneResponse(UserDetailResponse User, string Notice, bool SessionsEnded);

/// <summary>
/// Ответ действия поддержки «Отвязать внешний вход» (DELETE /auth/admin/users/{id}/external-logins/{provider}): способы входа после отвязки и итог побочных шагов.
/// </summary>
/// <param name="Methods">Способы входа человека после отвязки.</param>
/// <param name="Notice">Уведомление человеку: email или sms — отправлено; no_email — слать некуда; failed — отправить не удалось.</param>
/// <param name="SessionsEnded">false — сессии человека завершить не удалось: сессии, открытые через отвязанный вход, ещё живы; повторить можно действием «Выйти везде».</param>
public sealed record UnlinkExternalLoginResponse(Me.SignInMethodsResponse Methods, string Notice, bool SessionsEnded);
