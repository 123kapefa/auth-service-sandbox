using Microsoft.AspNetCore.Http;

namespace AuthService.Core.Features.Auth;

/// <summary>
/// Адрес /auth/callback этого сервиса. Одинаковый при уходе на вход и при обмене кода — так требует OIDC.
/// Схема и хост — из запроса (за прокси их исправляют forwarded headers); Keycloak пускает только адреса из своего списка.
/// </summary>
public static class CallbackUrl
{
    public const string PATH = "/auth/callback";

    /// <summary>Куда Keycloak возвращает браузер после выхода через вход сотрудников: главная сервиса (адрес разрешён клиенту сервиса в Keycloak).</summary>
    public static Uri PostLogout(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new Uri($"{request.Scheme}://{request.Host}/");
    }

    public static Uri For(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new Uri($"{request.Scheme}://{request.Host}{PATH}");
    }
}
