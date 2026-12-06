using AuthService.Core.Abstractions;
using AuthService.Domain.FirstSetup;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PlatformAuth;
using SharedKernel;

namespace AuthService.Core.Features.FirstSetup;

/// <summary>
/// Старт первичной настройки (ADR 0035). Один раз после запуска сервиса: если в проекте нет ни одного админа проекта (роль admin в приложении
/// сервиса входа), выпускает одноразовый код и печатает его в журнал; если админ есть — закрывает настройку. Keycloak может подняться позже сервиса,
/// поэтому при недоступности повторяет раз в <see cref="FirstSetupOptions.RetryEverySeconds"/> до <see cref="FirstSetupOptions.MaxStartupAttempts"/> раз;
/// после этого сдаётся (режим настройки не включается до следующего старта). Код печатается только в журнал и больше нигде: ни в метриках, ни в трассах.
/// </summary>
public sealed partial class FirstSetupInitializer(
    IServiceScopeFactory scopes,
    IOptions<FirstSetupOptions> options,
    IOptions<JwtAuthenticationOptions> authentication,
    TimeProvider time,
    ILogger<FirstSetupInitializer> logger) : BackgroundService
{
    private readonly FirstSetupOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            LogDisabled(logger);
            return;
        }

        for (int attempt = 1; attempt <= _options.MaxStartupAttempts && !stoppingToken.IsCancellationRequested; attempt++)
        {
            try
            {
                if (await RunOnceAsync(stoppingToken))
                {
                    return;
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                LogAttemptFailed(logger, attempt, _options.MaxStartupAttempts, exception);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(_options.RetryEverySeconds), time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        if (!stoppingToken.IsCancellationRequested)
        {
            LogGaveUp(logger);
        }
    }

    /// <summary>Один заход: true — решение принято (код выпущен, настройка закрыта или проекта ещё нет); false — Keycloak не ответил, повторить.</summary>
    public async Task<bool> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        IIdentityAdmin identityAdmin = scope.ServiceProvider.GetRequiredService<IIdentityAdmin>();
        IFirstSetupStore store = scope.ServiceProvider.GetRequiredService<IFirstSetupStore>();
        string clientId = authentication.Value.Audience;

        Result<bool, Error> admins = await ProjectAdmins.AnyAsync(identityAdmin, clientId, cancellationToken);
        if (admins.IsFailure)
        {
            if (admins.Error.Type == ErrorType.NOT_FOUND)
            {
                // Приложения сервиса входа (или роли admin) в Keycloak нет: проект не создан. Настройки здесь не будет — это ошибка установки.
                LogNoProject(logger, clientId);
                return true;
            }

            LogKeycloakUnavailable(logger, admins.Error.Type);
            return false;
        }

        // Память «настройка открыта» (вход решает по ней, куда вести) — сразу в курсе: иначе первые секунды вход ещё шёл бы мимо настройки.
        FirstSetupGate gate = scope.ServiceProvider.GetRequiredService<FirstSetupGate>();
        DateTimeOffset now = time.GetUtcNow();
        if (admins.Value)
        {
            await store.CloseAsync(now, cancellationToken);
            gate.ForgetOpenState();
            LogAlreadyConfigured(logger);
            return true;
        }

        // Проект с людьми, но без админа с прямой ролью (админы — через группу или составную роль): настройку не включаем, иначе вход у всех уходил бы на её страницу.
        if (!_options.AllowWithExistingPeople)
        {
            Result<bool, Error> people = await ProjectAdmins.AnyPeopleAsync(identityAdmin, cancellationToken);
            if (people.IsFailure)
            {
                LogKeycloakUnavailable(logger, people.Error.Type);
                return false;
            }

            if (people.Value)
            {
                await store.CloseAsync(now, cancellationToken);
                gate.ForgetOpenState();
                LogPeopleWithoutAdmin(logger);
                return true;
            }
        }

        string code = FirstSetupState.NewCode();
        await store.IssueAsync(FirstSetupState.Hash(code), now, _options.CodeLifetime, cancellationToken);
        gate.ForgetOpenState();
        LogCode(logger, code, _options.CodeLifetimeHours);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Первичная настройка выключена (FirstSetup:Enabled=false): первого админа создаёт scripts/project/add-admin.py.")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Первичная настройка не нужна: в проекте уже есть админ.")]
    private static partial void LogAlreadyConfigured(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Первичная настройка не включена: в проекте уже есть люди, но нет админа с прямой ролью admin (админы могут получать роль через группу). Первого админа создаёт scripts/project/add-admin.py; FirstSetup:AllowWithExistingPeople=true включит настройку и здесь.")]
    private static partial void LogPeopleWithoutAdmin(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Первичная настройка: приложения {ClientId} с ролью admin в Keycloak нет, проект не создан (scripts/project/create-project.sh).")]
    private static partial void LogNoProject(ILogger logger, string clientId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Первичная настройка: Keycloak не ответил ({ErrorType}), повторим.")]
    private static partial void LogKeycloakUnavailable(ILogger logger, ErrorType errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Первичная настройка: попытка {Attempt} из {Max} не удалась, повторим.")]
    private static partial void LogAttemptFailed(ILogger logger, int attempt, int max, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Первичная настройка: Keycloak так и не ответил при старте; режим настройки не включён до следующего запуска сервиса.")]
    private static partial void LogGaveUp(ILogger logger);

    // Код — секрет: единственное место, где он выводится. Уровень Warning, чтобы он не пропал при фильтре «только предупреждения и выше».
    [LoggerMessage(Level = LogLevel.Warning, Message = "ПЕРВИЧНАЯ НАСТРОЙКА: в проекте нет админа. Откройте сервис входа в браузере и введите одноразовый код: {Code} (действует {Hours} ч, новый — при перезапуске сервиса).")]
    private static partial void LogCode(ILogger logger, string code, int hours);
}
