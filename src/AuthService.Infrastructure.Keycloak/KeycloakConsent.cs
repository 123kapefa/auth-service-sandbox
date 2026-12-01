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
/// Согласие на обработку персональных данных через плагин Keycloak ({realm}/platform-consent/settings): читать и менять —
/// токеном служебной учётки с ролью realm manage-sign-in. Адрес ресурса — в одной константе (пока плагин не готов, это допущение).
/// </summary>
internal sealed partial class KeycloakConsent(
    HttpClient http,
    KeycloakServiceAccount serviceAccount,
    ILogger<KeycloakConsent> logger) : IProjectConsent
{
    private const string SETTINGS = "platform-consent/settings";

    public async Task<Result<ProjectConsentSettings, Error>> GetAsync(CancellationToken cancellationToken)
    {
        Result<SettingsRepresentation, Error> body = await SendAsync(HttpMethod.Get, null, cancellationToken);
        return body.Map(ToSettings);
    }

    public async Task<Result<ProjectConsentSettings, Error>> SetAsync(ProjectConsentSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var request = new SettingsRepresentation(settings.Enabled, settings.Version, settings.Url, settings.Text);
        Result<SettingsRepresentation, Error> body = await SendAsync(HttpMethod.Put, JsonContent.Create(request), cancellationToken);
        return body.Map(ToSettings);
    }

    private static ProjectConsentSettings ToSettings(SettingsRepresentation settings) =>
        new(settings.Enabled, settings.Version ?? string.Empty, settings.Url ?? string.Empty, string.IsNullOrWhiteSpace(settings.Text) ? null : settings.Text);

    private async Task<Result<SettingsRepresentation, Error>> SendAsync(HttpMethod method, HttpContent? content, CancellationToken cancellationToken)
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

        using var request = new HttpRequestMessage(method, new Uri(realm.Value, SETTINGS)) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Value);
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
                SettingsRepresentation? body = await message.Content.ReadFromJsonAsync<SettingsRepresentation>(cancellationToken);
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
        switch (message.StatusCode)
        {
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                LogNotPermitted(logger);
                return ProjectConsentErrors.NotPermitted();
            case HttpStatusCode.NotFound:
                LogNotInstalled(logger);
                return ProjectConsentErrors.NotInstalled();
            case HttpStatusCode.BadRequest:
                return ProjectConsentErrors.Rejected(await ReadErrorAsync(message, cancellationToken) ?? "Настройки согласия не приняты.");
            default:
                LogUnexpectedResponse(logger, (int)message.StatusCode);
                return IdentityProviderErrors.Unavailable();
        }
    }

    private static async Task<string?> ReadErrorAsync(HttpResponseMessage message, CancellationToken cancellationToken)
    {
        try
        {
            PluginError? error = await message.Content.ReadFromJsonAsync<PluginError>(cancellationToken);
            return string.IsNullOrWhiteSpace(error?.Error) ? null : error.Error;
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Keycloak is unreachable for project consent settings")]
    private static partial void LogUnreachable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Project consent settings response from Keycloak is not readable")]
    private static partial void LogUnreadable(ILogger logger, Exception? exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The service account may not read or change project consent settings: grant it the realm role manage-sign-in")]
    private static partial void LogNotPermitted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Keycloak has no platform-consent plugin: rebuild the Keycloak image")]
    private static partial void LogNotInstalled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unexpected project consent settings response from Keycloak: {StatusCode}")]
    private static partial void LogUnexpectedResponse(ILogger logger, int statusCode);

    private sealed record SettingsRepresentation(
        [property: JsonPropertyName("enabled")] bool Enabled,
        [property: JsonPropertyName("version")] string? Version,
        [property: JsonPropertyName("url")] string? Url,
        [property: JsonPropertyName("text")] string? Text);

    private sealed record PluginError([property: JsonPropertyName("error")] string? Error);
}
