using AuthService.Core.Abstractions;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using PlatformAuth;
using SharedKernel;

namespace AuthService.Core.Features.FirstSetup;

/// <summary>
/// Нужна ли сейчас первичная настройка: настройка открыта в базе <b>и</b> админа проекта всё ещё нет. Вторая половина важна для запасного пути: админа создали
/// скриптом (<c>add-admin.py</c>), пока код лежал в журнале, — настройка в базе осталась «открытой» до перезапуска, но экран нужен уже не был; такой случай закрывает
/// настройку сразу. Ответ запоминается на 5 секунд (каждый вход спрашивает, и на каждый вход дёргать базу и Keycloak незачем) и только пока настройка открыта в базе
/// обращается к Keycloak; закрытая настройка — одна проверка в памяти. Выключенная настройка (<c>FirstSetup:Enabled=false</c>) — «не нужна» всегда, без обращения к базе: код, выпущенный до выключения, вход не уводит (20.11). Любой сбой (база, Keycloak) — «не нужна» и в память не попадает: вход идёт обычным путём.
/// Создание админа этим ответом не решается: оно проверяет всё само (<see cref="FirstSetupHandler"/>).
/// </summary>
public sealed class FirstSetupAvailability(
    FirstSetupGate gate,
    IIdentityAdmin identityAdmin,
    IOptions<JwtAuthenticationOptions> authentication,
    IMemoryCache cache,
    IOptions<FirstSetupOptions> options)
{
    private static readonly TimeSpan _cacheFor = TimeSpan.FromSeconds(5);

    public async Task<bool> IsNeededAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return false; // настройка выключена в настройках: вход не уводим, даже если в базе остался выпущенный раньше код
        }

        if (cache.TryGetValue(FirstSetupGate.OPEN_CACHE_KEY, out bool known))
        {
            return known;
        }

        bool needed;
        try
        {
            needed = await gate.IsOpenAsync(cancellationToken);
            if (needed)
            {
                Result<bool, Error> any = await ProjectAdmins.AnyAsync(identityAdmin, authentication.Value.Audience, cancellationToken);
                if (any.IsFailure)
                {
                    return false; // Keycloak не ответил или проекта нет: не уводим людей на экран, который не сможет создать админа
                }

                if (any.Value)
                {
                    await gate.CloseAsync(cancellationToken); // админ уже есть: настройка закрыта навсегда (и память сброшена)
                    needed = false;
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return false;
        }

        cache.Set(FirstSetupGate.OPEN_CACHE_KEY, needed, _cacheFor);
        return needed;
    }
}
