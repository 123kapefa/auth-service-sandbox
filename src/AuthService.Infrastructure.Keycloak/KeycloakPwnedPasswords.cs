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
/// Проверка паролей по базам утечек через плагин Keycloak ({realm}/platform-pwned/settings): читать и менять — токеном служебной
/// учётки с ролью realm manage-sign-in.
/// </summary>
internal sealed partial class KeycloakPwnedPasswords(
    HttpClient http,
    KeycloakServiceAccount serviceAccount,
    ILogger<KeycloakPwnedPasswords> logger) : IProjectPwnedPasswords
{
    private const string SETTINGS = "platform-pwned/settings";

    public async Task<Result<ProjectPwnedPasswordsSettings, Error>> GetAsync(CancellationToken cancellationToken)
    {
        Result<SettingsRepresentation, Error> body = await SendAsync(HttpMethod.Get, null, cancellationToken);
        return body.Map(ToSettings);
    }

    public async Task<Result<ProjectPwnedPasswordsSettings, Error>> SetAsync(bool enabled, CancellationToken cancellationToken)
    {
        var request = new SettingsRepresentation(enabled, null);
        Result<SettingsRepresentation, Error> body = await SendAsync(HttpMethod.Put, JsonContent.Create(request), cancellationToken);
        return body.Map(ToSettings);
    }

    private static ProjectPwnedPasswordsSettings ToSettings(SettingsRepresentation settings) =>
        new(settings.Enabled, settings.Available ?? true);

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
                return ProjectPwnedPasswordsErrors.NotPermitted();
            case HttpStatusCode.NotFound:
                LogNotInstalled(logger);
                return ProjectPwnedPasswordsErrors.NotInstalled();
            case HttpStatusCode.BadRequest:
                return ProjectPwnedPasswordsErrors.Rejected(await ReadErrorAsync(message, cancellationToken) ?? "Настройка проверки паролей не принята.");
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Keycloak is unreachable for password check settings")]
    private static partial void LogUnreachable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Password check settings response from Keycloak is not readable")]
    private static partial void LogUnreadable(ILogger logger, Exception? exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The service account may not read or change password check settings: grant it the realm role manage-sign-in")]
    private static partial void LogNotPermitted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Keycloak has no platform-pwned plugin: rebuild the Keycloak image")]
    private static partial void LogNotInstalled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unexpected password check settings response from Keycloak: {StatusCode}")]
    private static partial void LogUnexpectedResponse(ILogger logger, int statusCode);

    private sealed record SettingsRepresentation(
        [property: JsonPropertyName("enabled")] bool Enabled,
        [property: JsonPropertyName("available"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Available);

    private sealed record PluginError([property: JsonPropertyName("error")] string? Error);
}
