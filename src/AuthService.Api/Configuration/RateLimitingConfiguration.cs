using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using AuthService.Core;
using AuthService.Core.Features.Invitations;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Net.Http.Headers;
using PlatformAuth;
using PlatformAuth.Errors;

namespace AuthService.Api.Configuration;

/// <summary>
/// 13.4: ограничения частоты запросов к тем адресам сервиса, которые открыты без входа или дороги для Keycloak и базы:
/// <c>/me/data-export</c> (выгрузка данных человека, 15.2 — по человеку из токена),
/// <c>/auth/login</c>, <c>/auth/refresh</c> и <c>/auth/invite/*</c> (ссылки приглашений, 14.7) — по IP клиента (за прокси — настоящий IP, см. ForwardedHeaders), <c>/auth/services/*</c> —
/// по ключу сервиса (client_id из токена), а запросы без действующего токена сервиса — по IP, строже.
/// Лимит — скользящее окно: без двойного всплеска на стыке окон. Превышение — 429 с Retry-After и обычным телом ошибки.
/// Пороги — секция <c>RateLimiting</c> (appsettings, переменные <c>RateLimiting__Login__PermitLimit</c> и т. п.); 0 в PermitLimit
/// снимает лимит этой политики, <c>RateLimiting:Enabled=false</c> — все лимиты. Коды на телефон и пароли ограничивает Keycloak и прокси
/// (docs/environments.md), здесь их нет.
/// </summary>
public static class RateLimitingConfiguration
{
    public const string SECTION = "RateLimiting";

    public const string POLICY_LOGIN = "login";
    public const string POLICY_REFRESH = "refresh";
    public const string POLICY_INVITE = "invite";
    public const string POLICY_SERVICES = "services";
    public const string POLICY_SERVICES_ANONYMOUS = "services_anonymous";
    public const string POLICY_DATA_EXPORT = "data_export";

    private const string DATA_EXPORT_PATH = "/me/data-export";

    public const string POLICY_ACCOUNT_DELETION = "account_deletion";
    public const string POLICY_FIRST_SETUP = "first_setup";
    public const string POLICY_EXTERNAL_LOGIN = "external_login";

    private const string FIRST_SETUP_PATH = "/auth/first-setup";

    /// <summary>Госуслуги из админки (PUT и POST …/esia/check): каждый вызов — запросы к Keycloak и сервису подписи, поэтому лимит на человека.</summary>
    private const string EXTERNAL_LOGIN_ESIA_PATH = "/auth/admin/external-login/esia";

    private const int SEGMENTS_PER_WINDOW = 6;

    public static IServiceCollection AddAuthServiceRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        RateLimitingOptions options = configuration.GetSection(SECTION).Get<RateLimitingOptions>() ?? new RateLimitingOptions();
        options.Validate();

        services.AddSingleton(options);
        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.OnRejected = WriteRejectionAsync;
            if (options.Enabled)
            {
                limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context => Partition(context, options));
            }
        });

        return services;
    }

    // Лимитер ставится после аутентификации (нужен client_id из токена сервиса), но до авторизации и эндпоинтов.
    public static IApplicationBuilder UseAuthServiceRateLimiting(this IApplicationBuilder app) => app.UseRateLimiter();

    /// <summary>IP клиента как ключ лимита: IPv4-в-IPv6 приводится к IPv4, IPv6 — к сети /64 (иначе один хост занимает 2^64 адресов).</summary>
    public static string ClientKey(HttpContext context)
    {
        IPAddress? address = context.Connection.RemoteIpAddress;
        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        byte[] bytes = address.GetAddressBytes();
        return string.Create(CultureInfo.InvariantCulture, $"{Convert.ToHexStringLower(bytes.AsSpan(0, 8))}::/64");
    }

    private static RateLimitPartition<string> Partition(HttpContext context, RateLimitingOptions options)
    {
        PathString path = context.Request.Path;
        if (path.StartsWithSegments("/auth/login", StringComparison.OrdinalIgnoreCase))
        {
            return Limited(POLICY_LOGIN, ClientKey(context), options.Login);
        }

        if (path.StartsWithSegments(FIRST_SETUP_PATH, StringComparison.OrdinalIgnoreCase))
        {
            // 16.1.1: чтение «открыта ли настройка» — как начало входа; отправка формы (перебор кода) — строго, по IP.
            return HttpMethods.IsGet(context.Request.Method)
                ? Limited(POLICY_LOGIN, ClientKey(context), options.Login)
                : Limited(POLICY_FIRST_SETUP, ClientKey(context), options.FirstSetup);
        }

        if (path.StartsWithSegments("/auth/refresh", StringComparison.OrdinalIgnoreCase))
        {
            return Limited(POLICY_REFRESH, ClientKey(context), options.Refresh);
        }

        if (path.StartsWithSegments(InviteUrl.PREFIX, StringComparison.OrdinalIgnoreCase))
        {
            return Limited(POLICY_INVITE, ClientKey(context), options.Invite);
        }

        if (path.StartsWithSegments(DATA_EXPORT_PATH, StringComparison.OrdinalIgnoreCase))
        {
            // 15.2: выгрузка данных — по человеку (sub из проверенного токена), чтобы общий IP за NAT не делил лимит; без токена — по IP.
            string? subject = context.User.Identity?.IsAuthenticated == true ? context.User.FindFirst(AuthClaims.SUBJECT)?.Value : null;
            return Limited(POLICY_DATA_EXPORT, string.IsNullOrEmpty(subject) ? ClientKey(context) : "user:" + subject, options.DataExport);
        }

        if (path.StartsWithSegments(EXTERNAL_LOGIN_ESIA_PATH, StringComparison.OrdinalIgnoreCase))
        {
            // 18.2: настройка и проверка Госуслуг — по человеку (sub из проверенного токена), без токена — по IP.
            string? subject = context.User.Identity?.IsAuthenticated == true ? context.User.FindFirst(AuthClaims.SUBJECT)?.Value : null;
            return Limited(POLICY_EXTERNAL_LOGIN, string.IsNullOrEmpty(subject) ? ClientKey(context) : "user:" + subject, options.ExternalLogin);
        }

        if (IsAccountDeletionChange(context.Request))
        {
            // Запрос и отмена удаления аккаунта — на человека (sub из проверенного токена), без токена — по IP.
            string? subject = context.User.Identity?.IsAuthenticated == true ? context.User.FindFirst(AuthClaims.SUBJECT)?.Value : null;
            return Limited(POLICY_ACCOUNT_DELETION, string.IsNullOrEmpty(subject) ? ClientKey(context) : subject, options.AccountDeletion);
        }

        if (path.StartsWithSegments("/auth/services", StringComparison.OrdinalIgnoreCase))
        {
            // Токен сервиса уже проверен (подпись, срок, отзыв): client_id в нём настоящий. Человек, чужой токен и запрос без токена
            // ключа сервиса не имеют — их считаем по IP.
            string? serviceClientId = context.User.Identity?.IsAuthenticated == true
                ? context.User.FindFirst(AuthClaims.CLIENT_ID)?.Value
                : null;
            return string.IsNullOrEmpty(serviceClientId)
                ? Limited(POLICY_SERVICES_ANONYMOUS, ClientKey(context), options.ServicesAnonymous)
                : Limited(POLICY_SERVICES, serviceClientId, options.Services);
        }

        return RateLimitPartition.GetNoLimiter("none");
    }

    // Чтение состояния (GET) не ограничиваем: кабинет его перечитывает; ограничены действия — запрос и отмена.
    private static bool IsAccountDeletionChange(HttpRequest request) =>
        request.Path.StartsWithSegments("/me/account-deletion", StringComparison.OrdinalIgnoreCase)
        && !HttpMethods.IsGet(request.Method);

    private static RateLimitPartition<string> Limited(string policy, string key, RateLimitRule rule) =>
        rule.PermitLimit <= 0
            ? RateLimitPartition.GetNoLimiter($"{policy}:off")
            : RateLimitPartition.GetSlidingWindowLimiter(
                $"{policy}:{key}",
                _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = rule.PermitLimit,
                    Window = TimeSpan.FromSeconds(rule.WindowSeconds),
                    SegmentsPerWindow = Math.Min(SEGMENTS_PER_WINDOW, rule.WindowSeconds),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                });

    private static async ValueTask WriteRejectionAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        HttpContext http = context.HttpContext;
        RateLimitingOptions options = http.RequestServices.GetRequiredService<RateLimitingOptions>();
        string policy = PolicyOf(http.Request, http.User);

        int retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan wait)
            ? (int)Math.Ceiling(wait.TotalSeconds)
            : options.WindowOf(policy);
        retryAfter = Math.Max(1, retryAfter);

        AuthMetrics.RateLimited(policy);
        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        http.Response.Headers[HeaderNames.RetryAfter] = retryAfter.ToString(CultureInfo.InvariantCulture);
        await ApiError.WriteAsync(
            http,
            StatusCodes.Status429TooManyRequests,
            ApiErrorCodes.RATE_LIMITED,
            $"Слишком много запросов. Повторите через {retryAfter} с.",
            transient: true);
    }

    private static string PolicyOf(HttpRequest request, System.Security.Claims.ClaimsPrincipal user)
    {
        PathString path = request.Path;
        if (path.StartsWithSegments(FIRST_SETUP_PATH, StringComparison.OrdinalIgnoreCase))
        {
            return HttpMethods.IsGet(request.Method) ? POLICY_LOGIN : POLICY_FIRST_SETUP;
        }

        if (path.StartsWithSegments("/auth/login", StringComparison.OrdinalIgnoreCase))
        {
            return POLICY_LOGIN;
        }

        if (path.StartsWithSegments("/auth/refresh", StringComparison.OrdinalIgnoreCase))
        {
            return POLICY_REFRESH;
        }

        if (path.StartsWithSegments(InviteUrl.PREFIX, StringComparison.OrdinalIgnoreCase))
        {
            return POLICY_INVITE;
        }

        if (path.StartsWithSegments(DATA_EXPORT_PATH, StringComparison.OrdinalIgnoreCase))
        {
            return POLICY_DATA_EXPORT;
        }

        if (path.StartsWithSegments("/me/account-deletion", StringComparison.OrdinalIgnoreCase))
        {
            return POLICY_ACCOUNT_DELETION;
        }

        if (path.StartsWithSegments(EXTERNAL_LOGIN_ESIA_PATH, StringComparison.OrdinalIgnoreCase))
        {
            return POLICY_EXTERNAL_LOGIN;
        }

        return user.Identity?.IsAuthenticated == true && !string.IsNullOrEmpty(user.FindFirst(AuthClaims.CLIENT_ID)?.Value)
            ? POLICY_SERVICES
            : POLICY_SERVICES_ANONYMOUS;
    }
}

/// <summary>Лимит: не больше PermitLimit запросов за WindowSeconds секунд; PermitLimit 0 — без лимита.</summary>
public sealed class RateLimitRule
{
    public int PermitLimit { get; set; }

    public int WindowSeconds { get; set; } = 60;
}

/// <summary>Секция RateLimiting. Значения по умолчанию — для проекта с сотнями людей; подберите под свою нагрузку.</summary>
public sealed class RateLimitingOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>Начало входа (GET /auth/login) с одного IP: человек нажимает «Войти» несколько раз, а не сотни.</summary>
    public RateLimitRule Login { get; set; } = new() { PermitLimit = 30, WindowSeconds = 60 };

    /// <summary>Обновление токенов (POST /auth/refresh) с одного IP: одна вкладка обновляет раз в минуты, но за NAT живут многие.</summary>
    public RateLimitRule Refresh { get; set; } = new() { PermitLimit = 120, WindowSeconds = 60 };

    /// <summary>Ссылки приглашений (GET /auth/invite/{token}) с одного IP: открывают без входа, поэтому строже входа — перебор токенов (256 бит) не страшен, но и нагрузку на базу не даём.</summary>
    public RateLimitRule Invite { get; set; } = new() { PermitLimit = 20, WindowSeconds = 60 };

    /// <summary>API для сервисов (/auth/services/*) на один ключ сервиса.</summary>
    public RateLimitRule Services { get; set; } = new() { PermitLimit = 600, WindowSeconds = 60 };

    /// <summary>Запросы к /auth/services/* без действующего токена сервиса — по IP: подбор и мусор не должны занимать чужие лимиты.</summary>
    public RateLimitRule ServicesAnonymous { get; set; } = new() { PermitLimit = 30, WindowSeconds = 60 };

    /// <summary>Выгрузка данных человека (GET /me/data-export, 15.2) на одного человека: файл собирается из сервера входа и базы — дорого, а нужен раз в долгое время.</summary>
    public RateLimitRule DataExport { get; set; } = new() { PermitLimit = 5, WindowSeconds = 3600 };
    /// <summary>Запрос и отмена удаления аккаунта (POST и DELETE /me/account-deletion) на одного человека: нажимают единицы раз, а не десятки.</summary>
    public RateLimitRule AccountDeletion { get; set; } = new() { PermitLimit = 5, WindowSeconds = 60 };

    /// <summary>Настройка и проверка Госуслуг из админки (PUT и POST /auth/admin/external-login/esia…, 18.2) на одного человека: нажимают единицы раз, а каждый вызов нагружает Keycloak и сервис подписи.</summary>
    public RateLimitRule ExternalLogin { get; set; } = new() { PermitLimit = 10, WindowSeconds = 60 };

    /// <summary>Отправка формы первичной настройки (POST /auth/first-setup, 16.1.1) с одного IP: код перебирают, а человек вводит его единицы раз.</summary>
    public RateLimitRule FirstSetup { get; set; } = new() { PermitLimit = 5, WindowSeconds = 3600 };

    /// <summary>Ошибка в настройке останавливает старт: молча выключенный или нулевой лимит хуже, чем отказ запуститься.</summary>
    public void Validate()
    {
        foreach ((string name, RateLimitRule rule) in new[]
        {
            (nameof(Login), Login), (nameof(Refresh), Refresh), (nameof(Invite), Invite), (nameof(Services), Services), (nameof(ServicesAnonymous), ServicesAnonymous),
            (nameof(DataExport), DataExport),
            (nameof(AccountDeletion), AccountDeletion),
            (nameof(FirstSetup), FirstSetup),
            (nameof(ExternalLogin), ExternalLogin),
        })
        {
            if (rule.PermitLimit < 0)
            {
                throw new InvalidOperationException($"{RateLimitingConfiguration.SECTION}:{name}:PermitLimit — не меньше 0 (0 — без лимита).");
            }

            if (rule.WindowSeconds is < 1 or > 86400)
            {
                throw new InvalidOperationException($"{RateLimitingConfiguration.SECTION}:{name}:WindowSeconds — от 1 до 86400 секунд.");
            }
        }
    }

    internal int WindowOf(string policy) =>
        policy switch
        {
            RateLimitingConfiguration.POLICY_LOGIN => Login.WindowSeconds,
            RateLimitingConfiguration.POLICY_REFRESH => Refresh.WindowSeconds,
            RateLimitingConfiguration.POLICY_INVITE => Invite.WindowSeconds,
            RateLimitingConfiguration.POLICY_SERVICES => Services.WindowSeconds,
            RateLimitingConfiguration.POLICY_DATA_EXPORT => DataExport.WindowSeconds,
            RateLimitingConfiguration.POLICY_ACCOUNT_DELETION => AccountDeletion.WindowSeconds,
            RateLimitingConfiguration.POLICY_FIRST_SETUP => FirstSetup.WindowSeconds,
            RateLimitingConfiguration.POLICY_EXTERNAL_LOGIN => ExternalLogin.WindowSeconds,
            _ => ServicesAnonymous.WindowSeconds,
        };
}
