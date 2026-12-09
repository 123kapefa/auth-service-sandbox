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
/// Внешний вход проекта через плагин Keycloak platform-external-login ({realm}/platform-external-login/providers/{alias}): все вызовы — токеном служебной учётки с ролью realm
/// manage-external-login. Права manage-identity-providers и manage-realm сервису входа для этого не нужны (ADR 0037). Секрет уходит только в теле запроса и нигде не пишется:
/// ни в логи, ни в сообщения об ошибках; ответ плагина его не содержит.
/// </summary>
internal sealed partial class KeycloakProjectExternalLogin(
    HttpClient http,
    KeycloakServiceAccount serviceAccount,
    ILogger<KeycloakProjectExternalLogin> logger) : IProjectExternalLogin
{
    private const string PATH = "platform-external-login/providers";

    public async Task<Result<ExternalLoginProvider, Error>> GetAsync(string alias, CancellationToken cancellationToken)
    {
        Result<ProviderRepresentation, Error> body = await SendAsync(HttpMethod.Get, alias, content: null, cancellationToken);
        return body.IsSuccess ? ToProvider(body.Value) : body.Error;
    }

    public async Task<Result<ExternalLoginProvider, Error>> SaveAsync(string alias, SaveExternalLogin save, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(save);
        Result<ProviderRepresentation, Error> body = await SendAsync(
            HttpMethod.Put, alias, new SaveRepresentation(save.ClientId, save.ClientSecret, save.Enabled), cancellationToken);
        return body.IsSuccess ? ToProvider(body.Value) : body.Error;
    }

    private static ExternalLoginProvider ToProvider(ProviderRepresentation provider) =>
        new(
            provider.Alias ?? string.Empty,
            provider.Configured,
            provider.Enabled,
            provider.ClientId,
            provider.SecretSet,
            provider.SecretHint,
            DateTimeOffset.TryParse(provider.SecretUpdatedAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset at) ? at : null,
            provider.CallbackUrl ?? string.Empty);

    private async Task<Result<ProviderRepresentation, Error>> SendAsync(HttpMethod method, string alias, object? content, CancellationToken cancellationToken)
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

        using var request = new HttpRequestMessage(method, new Uri(realm.Value, $"{PATH}/{Uri.EscapeDataString(alias)}"));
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
                ProviderRepresentation? body = await message.Content.ReadFromJsonAsync<ProviderRepresentation>(cancellationToken);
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
                return ExternalLoginErrors.NotPermitted();
            case HttpStatusCode.NotFound:
                if (string.Equals(error?.Error, "not_found", StringComparison.Ordinal))
                {
                    return ExternalLoginErrors.UnknownProvider();
                }

                LogNotInstalled(logger);
                return ExternalLoginErrors.NotInstalled();
            case HttpStatusCode.Conflict:
                return ExternalLoginErrors.Exists();
            case HttpStatusCode.BadRequest:
                return ExternalLoginErrors.Rejected(error?.Message ?? "Значение не принято.", error?.Field);
            case HttpStatusCode.InternalServerError when string.Equals(error?.Error, "not_configured", StringComparison.Ordinal):
                LogNotConfigured(logger);
                return ExternalLoginErrors.NotConfigured();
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Keycloak is unreachable for external login settings")]
    private static partial void LogUnreachable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "External login response from Keycloak is not readable")]
    private static partial void LogUnreadable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The service account may not manage external login: grant it the realm role manage-external-login")]
    private static partial void LogNotPermitted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Keycloak has no platform-external-login plugin: rebuild the Keycloak image")]
    private static partial void LogNotInstalled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "The realm is not ready for external login (no external login flows): run the realm migrations")]
    private static partial void LogNotConfigured(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unexpected external login response from Keycloak: {StatusCode}")]
    private static partial void LogUnexpectedResponse(ILogger logger, int statusCode);

    private sealed record SaveRepresentation(
        [property: JsonPropertyName("clientId")] string? ClientId,
        [property: JsonPropertyName("clientSecret")] string? ClientSecret,
        [property: JsonPropertyName("enabled")] bool? Enabled);

    private sealed record ProviderRepresentation(
        [property: JsonPropertyName("alias")] string? Alias,
        [property: JsonPropertyName("configured")] bool Configured,
        [property: JsonPropertyName("enabled")] bool Enabled,
        [property: JsonPropertyName("clientId")] string? ClientId,
        [property: JsonPropertyName("secretSet")] bool SecretSet,
        [property: JsonPropertyName("secretHint")] string? SecretHint,
        [property: JsonPropertyName("secretUpdatedAt")] string? SecretUpdatedAt,
        [property: JsonPropertyName("callbackUrl")] string? CallbackUrl);

    private sealed record PluginError(
        [property: JsonPropertyName("error")] string? Error,
        [property: JsonPropertyName("field")] string? Field,
        [property: JsonPropertyName("message")] string? Message);
}
