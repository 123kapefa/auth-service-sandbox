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
/// Поле номера проекта через плагин Keycloak ({realm}/platform-phone/settings): читать и менять — токеном служебной учётки с ролью realm
/// manage-sign-in. Меняется только страна по умолчанию.
/// </summary>
internal sealed partial class KeycloakPhoneSettings(
    HttpClient http,
    KeycloakServiceAccount serviceAccount,
    ILogger<KeycloakPhoneSettings> logger) : IProjectPhone
{
    private const string SETTINGS = "platform-phone/settings";

    public async Task<Result<ProjectPhoneSettings, Error>> GetAsync(CancellationToken cancellationToken)
    {
        Result<SettingsRepresentation, Error> body = await SendAsync(HttpMethod.Get, null, cancellationToken);
        return body.Map(ToSettings);
    }

    public async Task<Result<ProjectPhoneSettings, Error>> SetAsync(string defaultCountry, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultCountry);
        var request = new SettingsRepresentation(defaultCountry, null, null);
        Result<SettingsRepresentation, Error> body = await SendAsync(HttpMethod.Put, JsonContent.Create(request), cancellationToken);
        return body.Map(ToSettings);
    }

    private static ProjectPhoneSettings ToSettings(SettingsRepresentation settings) =>
        new(settings.DefaultCountry, ToCountries(settings.Countries), ToCountries(settings.Catalog));

    private static List<ProjectPhoneCountry> ToCountries(IReadOnlyList<CountryRepresentation>? countries) =>
        [.. (countries ?? []).Select(country => new ProjectPhoneCountry(country.Code, country.Name, country.Dial))];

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
                return ProjectPhoneErrors.NotPermitted();
            case HttpStatusCode.NotFound:
                LogNotInstalled(logger);
                return ProjectPhoneErrors.NotInstalled();
            case HttpStatusCode.BadRequest:
                return ProjectPhoneErrors.Rejected(await ReadErrorAsync(message, cancellationToken) ?? "Настройки поля номера не приняты.");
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Keycloak is unreachable for project phone settings")]
    private static partial void LogUnreachable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Project phone settings response from Keycloak is not readable")]
    private static partial void LogUnreadable(ILogger logger, Exception? exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The service account may not read or change project phone settings: grant it the realm role manage-sign-in")]
    private static partial void LogNotPermitted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Keycloak has no platform-phone plugin: rebuild the Keycloak image")]
    private static partial void LogNotInstalled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unexpected project phone settings response from Keycloak: {StatusCode}")]
    private static partial void LogUnexpectedResponse(ILogger logger, int statusCode);

    private sealed record SettingsRepresentation(
        [property: JsonPropertyName("defaultCountry")] string DefaultCountry,
        [property: JsonPropertyName("countries"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CountryRepresentation>? Countries,
        [property: JsonPropertyName("catalog"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CountryRepresentation>? Catalog);

    private sealed record CountryRepresentation(
        [property: JsonPropertyName("code")] string Code,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("dial")] string Dial);

    private sealed record PluginError([property: JsonPropertyName("error")] string? Error);
}
