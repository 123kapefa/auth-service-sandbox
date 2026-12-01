using Microsoft.AspNetCore.Http;

namespace AuthService.Core.Features.Invitations;

/// <summary>Адрес ссылки приглашения: схема и хост — из запроса админки (за прокси их исправляют forwarded headers), токен — в пути.</summary>
public static class InviteUrl
{
    public const string PREFIX = "/auth/invite";

    public static Uri For(HttpRequest request, string token)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrEmpty(token);
        return new Uri($"{request.Scheme}://{request.Host}{PREFIX}/{token}");
    }
}
