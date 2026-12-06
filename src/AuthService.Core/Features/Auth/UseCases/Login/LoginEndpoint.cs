using AuthService.Core.Features.Auth.Cookies;
using CSharpFunctionalExtensions;
using Framework.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using PlatformAuth;
using SharedKernel;
using IResult = Microsoft.AspNetCore.Http.IResult;

namespace AuthService.Core.Features.Auth.UseCases.Login;

/// <summary>
/// GET /auth/login?return_to=…&amp;reauth=true&amp;action=… — уход на страницу входа Keycloak.
/// reauth=true — войти заново даже при живой сессии: перед действием, которому нужен недавний вход (выдача admin).
/// action=update-password|update-email|configure-totp|register-passkey|configure-recovery-codes|delete-credential
/// (с credential=Id) — после входа страница действия на сервере входа (итог — action_status в return_to).
/// level=recent|second-factor — подтверждение действия (step-up, ADR 0031): вход заново; second-factor без настроенного второго
/// фактора — 409 auth.second_factor_not_configured вместо бесконечного круга.
/// app=clientId — вход в приложение: страницы входа и письма — в его оформлении (неверное значение не учитывается).
/// </summary>
public sealed class LoginEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app) => app.MapGet("/auth/login", Handle);

    private static async Task<IResult> Handle(
        [FromQuery(Name = "return_to")] string? returnTo,
        [FromQuery] bool? reauth,
        [FromQuery] string? action,
        [FromQuery] string? credential,
        [FromQuery] string? app,
        [FromQuery] string? level,
        HttpContext httpContext,
        CurrentUser currentUser,
        [FromServices] LoginHandler handler,
        [FromServices] LoginStateStore loginState,
        [FromServices] FirstSetup.FirstSetupAvailability firstSetup,
        CancellationToken cancellationToken)
    {
        // Пока в проекте нет админа и выпущен код, вместо входа — первичная настройка (ADR 0035). На настроенной установке — одна проверка в памяти.
        if (await firstSetup.IsNeededAsync(cancellationToken))
        {
            return Results.Redirect("/setup/");
        }

        Result<LoginStart, Error> start = await handler.Handle(returnTo, reauth == true, action, credential, app, CallbackUrl.For(httpContext.Request), cancellationToken, level, currentUser.Id);
        if (start.IsFailure)
        {
            return new EndpointResult<LoginStart>(start);
        }

        AuthMetrics.LoginStarted();
        loginState.Save(httpContext.Response, start.Value.State);
        return Results.Redirect(start.Value.RedirectTo.ToString());
    }
}
