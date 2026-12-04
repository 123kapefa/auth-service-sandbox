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
/// Требование второго фактора для ролей с правами управления через плагин Keycloak ({realm}/platform-admin-mfa/settings): читать и менять —
/// токеном служебной учётки с ролью realm manage-sign-in.
/// </summary>
internal sealed partial class KeycloakAdminSecondFactor(
    HttpClient http,
    KeycloakServiceAccount serviceAccount,
    ILogger<KeycloakAdminSecondFactor> logger) : IProjectAdminSecondFactor
{
    private const string SETTINGS = "platform-admin-mfa/settings";

    public async Task<Result<AdminSecondFactorSettings, Error>> GetAsync(CancellationToken cancellationToken)
    {
        Result<SettingsRepresentation, Error> body = await SendAsync(HttpMethod.Get, null, cancellationToken);
        return body.Map(ToSettings);
    }

    public async Task<Result<AdminSecondFactorSettings, Error>> SetAsync(AdminSecondFactorSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Result<SettingsRepresentation, Error> body = await SendAsync(
            HttpMethod.Put, JsonContent.Create(new SettingsRepresentation(settings.Enabled)), cancellationToken);
        return body.Map(ToSettings);
    }

    private static AdminSecondFactorSettings ToSettings(SettingsRepresentation settings) => new(settings.Enabled);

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
                return AdminSecondFactorErrors.NotPermitted();
            case HttpStatusCode.NotFound:
                LogNotInstalled(logger);
                return AdminSecondFactorErrors.NotInstalled();
            case HttpStatusCode.BadRequest:
                return AdminSecondFactorErrors.Rejected(await ReadErrorAsync(message, cancellationToken) ?? "Настройка не принята.");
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Keycloak is unreachable for the admin second factor setting")]
    private static partial void LogUnreachable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin second factor setting response from Keycloak is not readable")]
    private static partial void LogUnreadable(ILogger logger, Exception? exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The service account may not read or change the admin second factor setting: grant it the realm role manage-sign-in")]
    private static partial void LogNotPermitted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Keycloak has no platform-admin-mfa plugin: rebuild the Keycloak image")]
    private static partial void LogNotInstalled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unexpected admin second factor setting response from Keycloak: {StatusCode}")]
    private static partial void LogUnexpectedResponse(ILogger logger, int statusCode);

    private sealed record SettingsRepresentation([property: JsonPropertyName("enabled")] bool Enabled);

    private sealed record PluginError([property: JsonPropertyName("error")] string? Error);
}
