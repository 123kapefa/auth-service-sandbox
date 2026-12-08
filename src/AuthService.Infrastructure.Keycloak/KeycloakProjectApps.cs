using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using AuthService.Core.Abstractions;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using SharedKernel;

namespace AuthService.Infrastructure.Keycloak;

/// <summary>
/// Приложения проекта через плагин Keycloak platform-apps ({realm}/platform-apps/apps): все вызовы — токеном служебной учётки с ролью realm
/// manage-apps. Права manage-clients и manage-realm сервису входа для этого не нужны (ADR 0036).
/// </summary>
internal sealed partial class KeycloakProjectApps(
    HttpClient http,
    KeycloakServiceAccount serviceAccount,
    ILogger<KeycloakProjectApps> logger) : IProjectApps
{
    private const string PATH = "platform-apps/apps";

    public async Task<Result<IReadOnlyList<ProjectApp>, Error>> ListAsync(CancellationToken cancellationToken)
    {
        Result<List<AppRepresentation>, Error> body = await SendAsync<List<AppRepresentation>>(HttpMethod.Get, PATH, content: null, cancellationToken);
        return body.IsSuccess ? body.Value.ConvertAll(ToApp) : body.Error;
    }

    public async Task<Result<ProjectApp, Error>> CreateAsync(NewProjectApp app, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);
        Result<AppRepresentation, Error> body = await SendAsync<AppRepresentation>(
            HttpMethod.Post, PATH, new CreateRepresentation(app.Code, app.Name, app.DefaultRole, app.WebUrls), cancellationToken);
        return body.IsSuccess ? ToApp(body.Value) : body.Error;
    }

    public async Task<Result<ProjectApp, Error>> SetWebUrlsAsync(string code, IReadOnlyList<string> webUrls, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(webUrls);
        Result<AppRepresentation, Error> body = await SendAsync<AppRepresentation>(
            HttpMethod.Put, $"{PATH}/{Uri.EscapeDataString(code)}/web", new WebRepresentation(webUrls), cancellationToken);
        return body.IsSuccess ? ToApp(body.Value) : body.Error;
    }

    private static ProjectApp ToApp(AppRepresentation app) =>
        new(app.Code ?? string.Empty, app.Name ?? string.Empty, app.WebUrls ?? [], app.DefaultRole);

    private async Task<Result<T, Error>> SendAsync<T>(HttpMethod method, string path, object? content, CancellationToken cancellationToken)
        where T : class
    {
        Result<Uri, Error> realm = await serviceAccount.GetRealmBaseAsync(cancellationToken);
        if (realm.IsFailure)
        {
            return realm.Error;
        }

        Result<string, Error> token = await serviceAccount.GetTokenAsync(cancellationToken);
        if (token.IsFailure)
        {
            return token.Error;
        }

        using var request = new HttpRequestMessage(method, new Uri(realm.Value, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Value);
        if (content is not null)
        {
            request.Content = JsonContent.Create(content);
        }

        HttpResponseMessage message;
        try
        {
            message = await http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            LogUnreachable(logger, exception);
            return IdentityProviderErrors.Unavailable();
        }

        using (message)
        {
            if (!message.IsSuccessStatusCode)
            {
                return await ToErrorAsync(message, cancellationToken);
            }

            try
            {
                T? body = await message.Content.ReadFromJsonAsync<T>(cancellationToken);
                return body is null ? IdentityProviderErrors.Unavailable() : body;
            }
            catch (JsonException exception)
            {
                LogUnreadable(logger, exception);
                return IdentityProviderErrors.Unavailable();
            }
        }
    }

    private async Task<Error> ToErrorAsync(HttpResponseMessage message, CancellationToken cancellationToken)
    {
        PluginError? error = await ReadErrorAsync(message, cancellationToken);
        switch (message.StatusCode)
        {
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                LogNotPermitted(logger);
                return ProjectAppsErrors.NotPermitted();
            case HttpStatusCode.NotFound:
                if (string.Equals(error?.Error, "not_found", StringComparison.Ordinal))
                {
                    return IdentityProviderErrors.AppNotFound();
                }

                LogNotInstalled(logger);
                return ProjectAppsErrors.NotInstalled();
            case HttpStatusCode.Conflict:
                return ProjectAppsErrors.Exists();
            case HttpStatusCode.BadRequest:
                return ProjectAppsErrors.Rejected(error?.Message ?? "Значение не принято.", error?.Field);
            case HttpStatusCode.InternalServerError when string.Equals(error?.Error, "not_configured", StringComparison.Ordinal):
                LogNotConfigured(logger);
                return ProjectAppsErrors.NotConfigured();
            default:
                LogUnexpectedResponse(logger, (int)message.StatusCode);
                return IdentityProviderErrors.Unavailable();
        }
    }

    private static async Task<PluginError?> ReadErrorAsync(HttpResponseMessage message, CancellationToken cancellationToken)
    {
        try
        {
            return await message.Content.ReadFromJsonAsync<PluginError>(cancellationToken);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Keycloak is unreachable for project apps")]
    private static partial void LogUnreachable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Project apps response from Keycloak is not readable")]
    private static partial void LogUnreadable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The service account may not manage project apps: grant it the realm role manage-apps")]
    private static partial void LogNotPermitted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Keycloak has no platform-apps plugin: rebuild the Keycloak image")]
    private static partial void LogNotInstalled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "The realm is not ready for project apps (no permission for app clients): run the realm migrations")]
    private static partial void LogNotConfigured(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unexpected project apps response from Keycloak: {StatusCode}")]
    private static partial void LogUnexpectedResponse(ILogger logger, int statusCode);

    private sealed record CreateRepresentation(
        [property: JsonPropertyName("code")] string Code,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("defaultRole")] string? DefaultRole,
        [property: JsonPropertyName("webUrls")] IReadOnlyList<string> WebUrls);

    private sealed record WebRepresentation([property: JsonPropertyName("webUrls")] IReadOnlyList<string> WebUrls);

    private sealed record AppRepresentation(
        [property: JsonPropertyName("code")] string? Code,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("webUrls")] IReadOnlyList<string>? WebUrls,
        [property: JsonPropertyName("defaultRole")] string? DefaultRole);

    private sealed record PluginError(
        [property: JsonPropertyName("error")] string? Error,
        [property: JsonPropertyName("field")] string? Field,
        [property: JsonPropertyName("message")] string? Message);
}
