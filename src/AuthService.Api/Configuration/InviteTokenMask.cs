using AuthService.Core.Features.Invitations;
using Microsoft.AspNetCore.Http.Features;

namespace AuthService.Api.Configuration;

/// <summary>
/// 14.7: токен ссылки приглашения (<c>/auth/invite/{token}</c>) не должен попасть в журнал, трассы и метрики. Токен — в пути, а путь запроса ASP.NET Core
/// сам кладёт в область каждой записи журнала (<c>RequestPath</c>, формат JSON с областями) и в теги span (<c>url.path</c>) — в момент начала запроса, до любого
/// нашего middleware. Поэтому адрес подменяется раньше: фабрика контекста запроса сразу после создания заменяет путь ссылки на <c>/auth/invite/*</c>
/// (оригинал — в <c>Items</c>), а фильтр запуска (самый первый middleware, раньше UseRouting) возвращает его на место — маршрутизация и обработчик видят настоящий путь.
/// Рядом — отдельная политика лимита запросов «invite» (<see cref="RateLimitingConfiguration"/>); строку запроса к ссылке никто не пишет:
/// журнал запроса сервиса содержит шаблон маршрута, а не адрес.
/// </summary>
public static class InviteTokenMask
{
    /// <summary>Что видят журнал и трассы вместо токена.</summary>
    public const string MASKED_PATH = InviteUrl.PREFIX + "/*";

    private const string ORIGINAL_PATH = "AuthService.Invite.OriginalPath";

    public static IServiceCollection AddInviteTokenMask(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IHttpContextFactory>(provider => new MaskingContextFactory(new DefaultHttpContextFactory(provider)));
        services.AddTransient<IStartupFilter, RestoreFirst>();
        return services;
    }

    // Фильтр запуска выполняется раньше всего конвейера, в том числе раньше UseRouting, который минимальный хостинг ставит сам перед нашими middleware.
    private sealed class RestoreFirst : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                app.Use((context, nextMiddleware) =>
                {
                    if (context.Items.Remove(ORIGINAL_PATH, out object? original) && original is PathString path)
                    {
                        context.Request.Path = path;
                    }

                    return nextMiddleware(context);
                });
                next(app);
            };
    }

    private sealed class MaskingContextFactory(IHttpContextFactory inner) : IHttpContextFactory
    {
        public HttpContext Create(IFeatureCollection featureCollection)
        {
            HttpContext context = inner.Create(featureCollection);
            if (context.Request.Path.StartsWithSegments(InviteUrl.PREFIX, StringComparison.OrdinalIgnoreCase, out PathString rest) && rest.HasValue)
            {
                context.Items[ORIGINAL_PATH] = context.Request.Path;
                context.Request.Path = MASKED_PATH;
            }

            return context;
        }

        public void Dispose(HttpContext httpContext) => inner.Dispose(httpContext);
    }
}
