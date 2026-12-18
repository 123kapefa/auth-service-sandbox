using AuthService.Contracts.Auth;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Auth.Cookies;
using AuthService.Core.Features.Auth.ReturnUrls;
using AuthService.Core.Features.Auth.UseCases.SwitchMode;
using AuthService.Core.Features.Invitations;
using AuthService.Core.Features.NewDeviceNotices;
using AuthService.Core.Features.Phone;
using AuthService.Core.Features.Security;
using AuthService.Core.Features.SignInMethods;
using CSharpFunctionalExtensions;
using Framework.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using SharedKernel;
using IResult = Microsoft.AspNetCore.Http.IResult;

namespace AuthService.Core.Features.Auth.UseCases.Callback;

/// <summary>
/// GET /auth/callback?code&amp;state — возврат со страницы входа: cookie с токенами и редирект на return_to.
/// kc_action_status — итог действия с учётной записью (смена пароля, почты): уходит в return_to как action_status.
/// Браузер, с которого вошли, записывается к сессии — для раздела «Устройства» кабинета; с нового устройства человеку уходит уведомление (в фоне, 17.2). Вернулись после смены номера —
/// запись в журнал; после удаления своих учётных данных — снять выключенные способы входа, которые без них не действуют.
/// Вход, который сервис не узнал (метка входа истекла через 10 минут, вход начат во второй вкладке, открыта старая
/// страница Keycloak), — не ошибка для человека: Keycloak его уже впустил, поэтому браузер уходит на страницу по
/// умолчанию, а оттуда без сессии — на вход, который Keycloak пропустит без ввода.
/// </summary>
public sealed class CallbackEndpoint : IEndpoint
{
    private const string UPDATE_PHONE = "update-phone";
    private const string DELETE_CREDENTIAL = "delete-credential";

    public void MapEndpoint(IEndpointRouteBuilder app) => app.MapGet(CallbackUrl.PATH, Handle);

    // Исход входа для метрик: коротко и без подробностей ошибки.
    private static string LoginResult(Result<LoginCompleted, Error> completed, bool stateMissing)
    {
        if (completed.IsSuccess)
        {
            return "success";
        }

        if (stateMissing || AuthErrors.IsLostLogin(completed.Error))
        {
            return "state_lost";
        }

        if (completed.Error.Messages.Any(message => string.Equals(message.Code, "auth.login.denied", StringComparison.Ordinal)))
        {
            return "denied";
        }

        return completed.Error.Type switch
        {
            ErrorType.VALIDATION => "invalid",
            ErrorType.AUTHENTICATION => "exchange_rejected",
            _ => "exchange_error",
        };
    }

    private static async Task<IResult> Handle(
        [FromQuery] string? code,
        [FromQuery] string? state,
        [FromQuery] string? error,
        [FromQuery(Name = "error_description")] string? errorDescription,
        [FromQuery(Name = "kc_action_status")] string? actionStatus,
        HttpContext httpContext,
        [FromServices] CallbackHandler handler,
        [FromServices] LoginStateStore loginState,
        [FromServices] AuthCookieWriter cookies,
        [FromServices] LoginDeviceRecorder devices,
        [FromServices] NewDeviceNoticeDispatcher newDeviceNotices,
        [FromServices] PhoneChangeRecorder phoneChanges,
        [FromServices] SignInMethodsHandler signInMethods,
        [FromServices] ReturnUrlValidator returnUrls,
        [FromServices] InvitationAcceptance invitations,
        [FromServices] AdminModeOnLogin adminMode,
        CancellationToken cancellationToken)
    {
        LoginState? saved = loginState.Take(httpContext.Request, httpContext.Response);

        Result<LoginCompleted, Error> completed = await handler.Handle(
            new CallbackRequest(code, state, error, errorDescription),
            saved,
            actionStatus,
            CallbackUrl.For(httpContext.Request),
            cancellationToken);
        AuthMetrics.LoginFinished(LoginResult(completed, saved is null));
        if (completed.IsFailure && AuthErrors.IsLostLogin(completed.Error))
        {
            return Results.Redirect(ReturnUrlValidator.ToLocation(returnUrls.Resolve(null)));
        }

        if (completed.IsFailure)
        {
            return new EndpointResult<LoginCompleted>(completed);
        }

        string userAgent = httpContext.Request.Headers.UserAgent.ToString();
        if (await devices.RecordAsync(completed.Value.Tokens.AccessToken, userAgent, cancellationToken) is { } recorded)
        {
            // Уведомление о новом устройстве (17.2) — в фоне: вход его не ждёт и от его сбоя не зависит.
            newDeviceNotices.Schedule(
                recorded.UserId, recorded.SessionId, userAgent, MaskedAddress.Of(httpContext.Connection.RemoteIpAddress), newDeviceNotices.DevicesLink(httpContext.Request));
        }

        if (string.Equals(saved?.Action, UPDATE_PHONE, StringComparison.Ordinal) && string.Equals(actionStatus, "success", StringComparison.Ordinal))
        {
            await phoneChanges.RecordAsync(completed.Value.Tokens.AccessToken, cancellationToken);
        }

        if (string.Equals(saved?.Action, DELETE_CREDENTIAL, StringComparison.Ordinal) && string.Equals(actionStatus, "success", StringComparison.Ordinal))
        {
            await signInMethods.ForgetSuspendedAfterLoginAsync(completed.Value.Tokens.AccessToken, cancellationToken);
        }

        string returnTo = completed.Value.ReturnTo;
        if (saved?.InvitationId is { } invitationId)
        {
            // Вход по ссылке приглашения (14.7): человек уже вошёл, поэтому отказ принять приглашение (чужой адрес, срок, отзыв) не отменяет вход —
            // он попадает в приложение с кодом причины в адресе возврата, а роли не получает.
            UnitResult<Error> accepted = await invitations.AcceptAsync(invitationId, completed.Value.Tokens.AccessToken, cancellationToken);
            returnTo = accepted.IsSuccess
                ? ReturnQuery.With(returnTo, "invitation", "accepted")
                : ReturnQuery.With(returnTo, "invitation_error", accepted.Error.Messages.Count > 0 ? accepted.Error.Messages[0].Code : "invitation.failed");
        }

        // Вход в админку включает режим админа сам, если режим ещё не выбирали (20.7).
        TokenSet tokens = await adminMode.ApplyAsync(completed.Value.Tokens, returnUrls.Resolve(returnTo), cancellationToken);
        cookies.SetTokens(httpContext.Response, tokens, httpContext.Request, viaStaff: saved?.ViaStaff == true);
        // Адрес возврата проверяется ещё раз: он лежит в cookie, выданной до обновления правил проверки (cookie живёт 10 минут).
        return Results.Redirect(ReturnUrlValidator.ToLocation(returnUrls.Resolve(returnTo)));
    }
}
