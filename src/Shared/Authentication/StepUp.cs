using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace PlatformAuth;

/// <summary>Секция StepUp: срок «свежего» входа для действий с подтверждением (step-up, ADR 0031).</summary>
public sealed class StepUpOptions
{
    public const string SECTION_NAME = "StepUp";

    /// <summary>Срок по умолчанию, минут: так же сервис входа проверяет «вход не старше 5 минут» в своих чувствительных действиях.</summary>
    public const int DEFAULT_RECENT_MINUTES = 5;

    /// <summary>
    /// Повторный вход не старше стольких минут (по умолчанию 5), минимум 1. 0 и меньше запрещены: срок «ноль» делал любой вход
    /// уже не свежим — человек возвращался с входа и снова получал 401, бесконечный цикл подтверждения.
    /// </summary>
    public int RecentMinutes { get; init; } = DEFAULT_RECENT_MINUTES;

    /// <summary>Срок в секундах.</summary>
    public int MaxAgeSeconds => RecentMinutes * 60;
}

/// <summary>Проверка секции StepUp при старте: срок — от 1 минуты до суток.</summary>
public sealed class StepUpOptionsValidator : IValidateOptions<StepUpOptions>
{
    public ValidateOptionsResult Validate(string? name, StepUpOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.RecentMinutes is >= 1 and <= 24 * 60
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail($"{StepUpOptions.SECTION_NAME}:RecentMinutes must be between 1 and 1440 minutes.");
    }
}

/// <summary>Что требуется от человека, чтобы выполнить действие: уровень и срок (в тело ответа 401 auth.step_up_required).</summary>
/// <param name="Level">recent или second-factor.</param>
/// <param name="MaxAgeSeconds">Вход (и фактор) не старше стольких секунд.</param>
public sealed record StepUpDemand(string Level, int MaxAgeSeconds);

/// <summary>
/// Уровни подтверждения действия и их проверка по claims токена. Уровень права — из claim step_up (его кладёт сервер входа:
/// максимум из объявленного кодом приложения и выставленного админом проекта), свежесть — из auth_time и mfa_at.
/// Токены сервисов (client_credentials) подтверждения не касается: у них нет человека, который мог бы подтвердить.
/// </summary>
public static class StepUp
{
    public const string RECENT = "recent";
    public const string SECOND_FACTOR = "second-factor";

    /// <summary>
    /// Второй фактор был в этом входе: mfa_at не раньше auth_time минус столько секунд. Фактор вводят до конца входа
    /// (после него ещё бывают согласие, предложение ключа), поэтому mfa_at немного раньше auth_time — но не на целый вход.
    /// </summary>
    public const int SECOND_FACTOR_TOLERANCE_SECONDS = 300;

    /// <summary>Уровень права для человека: none/пусто → null (подтверждение не нужно).</summary>
    public static string? LevelOf(ClaimsPrincipal user, string permission)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(permission);
        if (user.FindFirst(AuthClaims.CLIENT_ID) is not null)
        {
            return null; // токен сервиса по ключу: подтверждать некому
        }

        string? json = user.FindFirstValue(AuthClaims.STEP_UP);
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty(permission, out JsonElement level)
                || level.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            return level.GetString() switch
            {
                RECENT => RECENT,
                SECOND_FACTOR => SECOND_FACTOR,
                null or "" or "none" => null,
                _ => SECOND_FACTOR, // уровень новее пакета: строже безопаснее, чем пропустить
            };
        }
        catch (JsonException)
        {
            return null; // не JSON — как будто claim нет
        }
    }

    /// <summary>
    /// Что нужно сделать человеку, чтобы выполнить действие по праву: null — ничего (права нет, уровня нет, токен сервиса или
    /// подтверждение свежее). recent: auth_time моложе срока. second-factor: свежесть = max(auth_time, mfa_at) моложе срока
    /// и mfa_at не раньше auth_time минус <see cref="SECOND_FACTOR_TOLERANCE_SECONDS"/> (фактор был в этом входе, а не в прошлом).
    /// </summary>
    public static StepUpDemand? DemandFor(ClaimsPrincipal user, string permission, DateTimeOffset now, StepUpOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string? level = LevelOf(user, permission);
        if (level is null)
        {
            return null;
        }

        long? authTime = Seconds(user, AuthClaims.AUTH_TIME);
        long mfaAt = Seconds(user, AuthClaims.MFA_AT) ?? 0;
        long nowSeconds = now.ToUnixTimeSeconds();
        int maxAge = options.MaxAgeSeconds;
        bool fresh = authTime is { } loggedIn && nowSeconds - Math.Max(loggedIn, mfaAt) < maxAge;
        if (fresh && string.Equals(level, SECOND_FACTOR, StringComparison.Ordinal))
        {
            fresh = mfaAt > 0 && mfaAt >= authTime!.Value - SECOND_FACTOR_TOLERANCE_SECONDS;
        }

        return fresh ? null : new StepUpDemand(level, maxAge);
    }

    private static long? Seconds(ClaimsPrincipal user, string claim) =>
        long.TryParse(user.FindFirstValue(claim), NumberStyles.Integer, CultureInfo.InvariantCulture, out long seconds) ? seconds : null;
}

/// <summary>Действие по праву требует подтверждения (step-up): в политике рядом с <see cref="PermissionRequirement"/>.</summary>
public sealed class StepUpRequirement(string permission) : IAuthorizationRequirement
{
    public string Permission { get; } = permission;
}

/// <summary>
/// Пропускает, если права нет (это 403 от PermissionRequirement, а не 401), уровня нет или подтверждение свежее; иначе —
/// не пропускает: PlatformAuthorizationResultHandler ответит 401 auth.step_up_required.
/// </summary>
internal sealed class StepUpRequirementHandler(IPermissionResolver resolver, IOptions<StepUpOptions> options, TimeProvider timeProvider)
    : AuthorizationHandler<StepUpRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, StepUpRequirement requirement)
    {
        if (!resolver.GetPermissions(context.User).Contains(requirement.Permission)
            || StepUp.DemandFor(context.User, requirement.Permission, timeProvider.GetUtcNow(), options.Value) is null)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
