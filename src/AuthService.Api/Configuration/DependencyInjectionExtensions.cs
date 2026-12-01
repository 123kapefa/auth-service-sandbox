using AuthService.Core;
using AuthService.Infrastructure.Postgres;

namespace AuthService.Api.Configuration;

/// <summary>Всё, что сервис регистрирует в DI. Каждая область — своим вызовом из своего файла.</summary>
public static class DependencyInjectionExtensions
{
    public static IServiceCollection AddAuthServiceRegistrations(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddAuthServiceForwardedHeaders(configuration);
        services.AddAuthServiceAuthentication(configuration);
        services.AddAuthServiceRateLimiting(configuration);
        services.AddCore(configuration);
        services.AddInfrastructurePostgres(configuration);
        services.AddAuthServiceHealthChecks();
        services.AddAuthServiceOpenApi();
        services.AddAuthServiceMetrics(configuration);
        services.AddAuthServiceTelemetry(configuration);
        services.AddInviteTokenMask();

        return services;
    }
}
