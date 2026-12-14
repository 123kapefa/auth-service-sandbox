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
    StaffTokenCache cache,
    TimeProvider timeProvider,
    ILogger<HttpStaffDirectory> logger) : IStaffDirectory
{
    private static readonly TimeSpan s_reserve = TimeSpan.FromSeconds(30);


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
        await cache.Lock.WaitAsync(cancellationToken);
        try
        {
            if (cache.Token is not null && timeProvider.GetUtcNow() < cache.Until)
            {
                return cache.Token;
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

            cache.Token = body.AccessToken;
            cache.Until = timeProvider.GetUtcNow().AddSeconds(Math.Max(0, body.ExpiresIn)) - s_reserve;
            return cache.Token;
        }
        finally
        {
            cache.Lock.Release();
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

/// <summary>
/// Кэш токена ключа проекта во входе сотрудников. Типизированный HttpClient создаётся заново на каждую зависимость, поэтому состояние живёт в этом объекте — один на процесс
/// (регистрируется singleton). Настройки ключа одни, поэтому кэш один.
/// </summary>
internal sealed class StaffTokenCache : IDisposable
{
    public SemaphoreSlim Lock { get; } = new(1, 1);

    public string? Token { get; set; }

    public DateTimeOffset Until { get; set; }

    public void Dispose() => Lock.Dispose();
}
