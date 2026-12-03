using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace PlatformAuth;

public static class PermissionExtensions
{
    /// <summary>Права из токена (claim permissions — по активному режиму) и CurrentUser («кто вызвал») для эндпоинтов.</summary>
    public static IServiceCollection AddPlatformPermissions(this IServiceCollection services)
    {
        services.AddOptions();
        services.AddSingleton<IPermissionResolver, TokenPermissionResolver>();
        services.AddSingleton<IAuthorizationHandler, PermissionRequirementHandler>();

        // Подтверждение действий (step-up, ADR 0031): срок — секция StepUp (AddPlatformJwtAuthentication привязывает её к конфигурации сервиса).
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<StepUpOptions>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<StepUpOptions>, StepUpOptionsValidator>());
        services.AddSingleton<IAuthorizationHandler, StepUpRequirementHandler>();
        services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();

        services.AddHttpContextAccessor();
        services.AddScoped<CurrentUser>();

        return services;
    }

    /// <summary>
    /// Эндпоинт требует все перечисленные права. Без токена → 401, без права → 403. Если у права есть подтверждение (step-up, claim
    /// step_up токена) и вход человека не свежий — 401 <c>auth.step_up_required</c> с уровнем и сроком; клиент отправляет человека
    /// подтвердить вход (<c>/auth/login?reauth=true&amp;level=…</c>) и повторяет запрос.
    /// </summary>
    public static TBuilder RequirePermissions<TBuilder>(this TBuilder builder, params string[] permissions)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(permissions);

        return builder.RequireAuthorization([.. permissions.Select(ToPolicyName)]);
    }

    public static string ToPolicyName(string permission) => PermissionPolicyProvider.POLICY_PREFIX + permission;
}
