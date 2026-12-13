using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Installation;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace AuthService.Infrastructure.Keycloak;

/// <summary>
/// Обращение проекта ко входу сотрудников (19.6): токен ключа проекта (client credentials в realm staff, кэшируется до срока) и POST /auth/services/colleague-accounts.
/// Любой сбой — одна ошибка «вход сотрудников недоступен»: приглашение без рабочего аккаунта получателю бесполезно, поэтому проект его не создаёт.
/// </summary>
internal sealed partial class HttpStaffDirectory(
    HttpClient httpClient,
    IOptions<StaffDirectoryOptions> options,
    TimeProvider timeProvider,
    ILogger<HttpStaffDirectory> logger) : IStaffDirectory, IDisposable
{
    private static readonly TimeSpan _tokenReserve = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _token;
    private DateTimeOffset _tokenUntil;

    public void Dispose() => _tokenLock.Dispose();

    public async Task<UnitResult<Error>> EnsureColleagueAccountAsync(string channel, string address, CancellationToken cancellationToken)
    {
        StaffDirectoryOptions settings = options.Value;
        if (!settings.IsConfigured)
        {
            LogNotConfigured(logger);
            return Unavailable();
        }

        try
        {
            string? token = await TokenAsync(settings, cancellationToken);
            if (token is null)
            {
                return Unavailable();
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(settings.ServiceUrl.TrimEnd('/') + "/"), "auth/services/colleague-accounts"))
            {
                Content = JsonContent.Create(new { channel, address }),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("X-Requested-With", "XMLHttpRequest");
            using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return UnitResult.Success<Error>();
            }

            LogRejected(logger, (int)response.StatusCode);
            return Unavailable();
        }
        catch (HttpRequestException exception)
        {
            LogUnreachable(logger, exception);
            return Unavailable();
        }
    }

    private async Task<string?> TokenAsync(StaffDirectoryOptions settings, CancellationToken cancellationToken)
    {
        await _tokenLock.WaitAsync(cancellationToken);
        try
        {
            if (_token is not null && timeProvider.GetUtcNow() < _tokenUntil)
            {
                return _token;
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(settings.TokenUrl))
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["grant_type"] = "client_credentials",
                    ["client_id"] = settings.ClientId,
                    ["client_secret"] = settings.ClientSecret,
                }),
            };
            using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                LogRejected(logger, (int)response.StatusCode);
                return null;
            }

            TokenResponse? body = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken);
            if (body is null || string.IsNullOrEmpty(body.AccessToken))
            {
                return null;
            }

            _token = body.AccessToken;
            _tokenUntil = timeProvider.GetUtcNow().AddSeconds(Math.Max(0, body.ExpiresIn)) - _tokenReserve;
            return _token;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private static Error Unavailable() =>
        Error.Failure("invitation.staff_unavailable", "Вход сотрудников сейчас недоступен: приглашение не создано. Повторите позже или обратитесь к администратору установки.");

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);

    [LoggerMessage(Level = LogLevel.Error, Message = "StaffDirectory не настроен (ServiceUrl, TokenUrl, ClientId, ClientSecret): приглашения коллег в проекте со StaffLogin не создаются.")]
    private static partial void LogNotConfigured(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Вход сотрудников отказал: {StatusCode}.")]
    private static partial void LogRejected(ILogger logger, int statusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Вход сотрудников недоступен.")]
    private static partial void LogUnreachable(ILogger logger, Exception exception);
}
