using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace PlatformAuth.Errors;

/// <summary>
/// Причина отказа для тела ответа (14.4): политика «нужно право» → 403 <c>auth.permission_missing</c>, «нужен другой режим» → <c>auth.mode_required</c>, «только человек» /
/// «только сервис по ключу» → <c>auth.user_only</c> / <c>auth.service_only</c>, остальное — <c>auth.forbidden</c>. Причину кладёт сюда стандартный обработчик результата авторизации,
/// а тело пишет событие JwtBearer.OnForbidden (там причины уже нет).
/// <para>
/// Исключение — подтверждение действия (step-up, 17.5, ADR 0031): право есть, но вход не свежий (или нет второго фактора) — это не «запрещено», а «подтвердите»:
/// ответ 401 <c>auth.step_up_required</c> с уровнем и сроком в error.details и заголовком WWW-Authenticate (RFC 9470: insufficient_user_authentication, max_age).
/// Пишет его сам этот обработчик. Если вместе со step-up не выполнено что-то ещё (нет другого права), ответ обычный 403: подтверждение всё равно не помогло бы.
/// </para>
/// </summary>
public sealed class PlatformAuthorizationResultHandler(IOptions<StepUpOptions> stepUpOptions, TimeProvider timeProvider) : IAuthorizationMiddlewareResultHandler
{
    internal const string FORBIDDEN_REASON_ITEM = "PlatformAuth.ForbiddenReason";

    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(authorizeResult);
        if (authorizeResult.Forbidden)
        {
            if (StepUpDemandOf(context, authorizeResult.AuthorizationFailure) is { } demand)
            {
                return WriteStepUpRequiredAsync(context, demand);
            }

            context.Items[FORBIDDEN_REASON_ITEM] = ReasonOf(authorizeResult.AuthorizationFailure);
        }

        return _default.HandleAsync(next, context, policy, authorizeResult);
    }

    internal static (string Code, string Message) ReasonOf(HttpContext context) =>
        context.Items.TryGetValue(FORBIDDEN_REASON_ITEM, out object? reason) && reason is (string, string)
            ? ((string, string))reason
            : (ApiErrorCodes.FORBIDDEN, "Недостаточно прав для этого действия.");

    // Не выполнено только подтверждение: самое строгое из требуемых (second-factor строже recent).
    private StepUpDemand? StepUpDemandOf(HttpContext context, AuthorizationFailure? failure)
    {
        if (failure is null || failure.FailedRequirements.Any(requirement => requirement is not StepUpRequirement))
        {
            return null;
        }

        StepUpDemand? strictest = null;
        foreach (StepUpRequirement requirement in failure.FailedRequirements.OfType<StepUpRequirement>())
        {
            StepUpDemand? demand = StepUp.DemandFor(context.User, requirement.Permission, timeProvider.GetUtcNow(), stepUpOptions.Value);
            if (demand is not null && (strictest is null || string.Equals(demand.Level, StepUp.SECOND_FACTOR, StringComparison.Ordinal)))
            {
                strictest = demand;
            }
        }

        return strictest;
    }

    private static Task WriteStepUpRequiredAsync(HttpContext context, StepUpDemand demand)
    {
        bool secondFactor = string.Equals(demand.Level, StepUp.SECOND_FACTOR, StringComparison.Ordinal);
        string maxAge = demand.MaxAgeSeconds.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers[HeaderNames.WWWAuthenticate] =
            $"Bearer error=\"insufficient_user_authentication\", error_description=\"step-up required: {demand.Level}\", max_age=\"{maxAge}\""
            + (secondFactor ? $", acr_values=\"{StepUp.SECOND_FACTOR}\"" : string.Empty);
        return ApiError.WriteAsync(
            context,
            StatusCodes.Status401Unauthorized,
            ApiErrorCodes.STEP_UP_REQUIRED,
            secondFactor
                ? "Для этого действия нужно подтвердить вход вторым фактором: войдите заново с кодом из приложения или ключом доступа."
                : "Для этого действия нужно подтвердить вход: войдите заново.",
            details: new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["level"] = demand.Level,
                ["maxAgeSeconds"] = demand.MaxAgeSeconds,
            });
    }

    private static (string Code, string Message) ReasonOf(AuthorizationFailure? failure)
    {
        foreach (IAuthorizationRequirement requirement in failure?.FailedRequirements ?? [])
        {
            switch (requirement)
            {
                case PermissionRequirement:
                    return (ApiErrorCodes.PERMISSION_MISSING, "Недостаточно прав: нужного права нет у вашей роли в этом приложении.");
                case ActiveModeRequirement:
                    return (ApiErrorCodes.MODE_REQUIRED, "Действие недоступно в текущем режиме: переключите режим и повторите.");
                case Microsoft.AspNetCore.Authorization.Infrastructure.ClaimsAuthorizationRequirement claimRequirement
                    when string.Equals(claimRequirement.ClaimType, AuthClaims.CLIENT_ID, StringComparison.Ordinal):
                    return (ApiErrorCodes.SERVICE_ONLY, "Это действие доступно только сервису по ключу доступа, а не человеку.");
                case Microsoft.AspNetCore.Authorization.Infrastructure.AssertionRequirement:
                    return (ApiErrorCodes.USER_ONLY, "Это действие доступно только человеку, а не сервису по ключу доступа.");
                default:
                    break;
            }
        }

        return (ApiErrorCodes.FORBIDDEN, "Недостаточно прав для этого действия.");
    }
}
