using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;

namespace PlatformAuth.Errors;

/// <summary>
/// Причина отказа 403 для тела ответа (14.4): политика «нужно право» → <c>auth.permission_missing</c>, «нужен другой режим» → <c>auth.mode_required</c>, «только человек» /
/// «только сервис по ключу» → <c>auth.user_only</c> / <c>auth.service_only</c>, остальное — <c>auth.forbidden</c>. Причину кладёт сюда стандартный обработчик результата авторизации,
/// а тело пишет событие JwtBearer.OnForbidden (там причины уже нет).
/// </summary>
public sealed class PlatformAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    internal const string FORBIDDEN_REASON_ITEM = "PlatformAuth.ForbiddenReason";

    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(authorizeResult);
        if (authorizeResult.Forbidden)
        {
            context.Items[FORBIDDEN_REASON_ITEM] = ReasonOf(authorizeResult.AuthorizationFailure);
        }

        return _default.HandleAsync(next, context, policy, authorizeResult);
    }

    internal static (string Code, string Message) ReasonOf(HttpContext context) =>
        context.Items.TryGetValue(FORBIDDEN_REASON_ITEM, out object? reason) && reason is (string, string)
            ? ((string, string))reason
            : (ApiErrorCodes.FORBIDDEN, "Недостаточно прав для этого действия.");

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
