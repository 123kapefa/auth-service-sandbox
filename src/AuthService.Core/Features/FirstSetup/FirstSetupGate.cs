using AuthService.Core.Abstractions;
using AuthService.Domain.FirstSetup;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace AuthService.Core.Features.FirstSetup;

/// <summary>
/// Дверь первичной настройки (ADR 0035): открыта ли настройка в базе и подходит ли введённый код. Нужна ли настройка на самом деле (есть ли уже админ) —
/// <see cref="FirstSetupAvailability"/>. Состояние в базе, поэтому все экземпляры сервиса
/// видят одно и то же. Любой отказ снаружи выглядит одинаково (404 у закрытой настройки, 403 у неверного кода) — какой именно, знает только метрика.
/// </summary>
public sealed class FirstSetupGate(IFirstSetupStore store, IOptions<FirstSetupOptions> options, TimeProvider time, IMemoryCache cache)
{
    /// <summary>Ключ памяти «настройка открыта» (тестам нужно сбросить её после выпуска кода в обход шлюза).</summary>
    public const string OPEN_CACHE_KEY = "first-setup:open";
    /// <summary>
    /// Настройка открыта: включена в настройках (<c>FirstSetup:Enabled</c>; выключенная закрыта, даже если код выпущен раньше — 20.11), код выпущен, не закрыт и не просрочен.
    /// Всегда по базе — решает доступ к созданию админа.
    /// </summary>
    public Task<bool> IsOpenAsync(CancellationToken cancellationToken) =>
        options.Value.Enabled ? store.IsOpenAsync(time.GetUtcNow(), cancellationToken) : Task.FromResult(false);

    /// <summary>Сбросить память: настройка только что закрылась, вход не должен вести на её экран.</summary>
    public void ForgetOpenState() => cache.Remove(OPEN_CACHE_KEY);

    /// <summary>Проверить код: ввод приводится к виду кода (регистр, дефисы и пробелы не важны), пустой ввод — неверный код без обращения к базе.</summary>
    public Task<FirstSetupAttempt> CheckCodeAsync(string? code, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 64)
        {
            return Task.FromResult(FirstSetupAttempt.Wrong);
        }

        return store.TryAttemptAsync(FirstSetupState.Hash(code), time.GetUtcNow(), options.Value.MaxAttempts, cancellationToken);
    }

    /// <summary>Занять создание админа (настройка закрывается; true получает один из одновременных запросов).</summary>
    public async Task<bool> TryClaimAsync(CancellationToken cancellationToken)
    {
        bool claimed = await store.TryClaimAsync(time.GetUtcNow(), cancellationToken);
        if (claimed)
        {
            ForgetOpenState();
        }

        return claimed;
    }

    /// <summary>Вернуть занятую настройку: создать админа не вышло, попробовать снова можно.</summary>
    public async Task ReleaseAsync(CancellationToken cancellationToken)
    {
        await store.ReleaseAsync(cancellationToken);
        ForgetOpenState();
    }

    /// <summary>Закрыть настройку: админ создан.</summary>
    public async Task CloseAsync(CancellationToken cancellationToken)
    {
        await store.CloseAsync(time.GetUtcNow(), cancellationToken);
        ForgetOpenState();
    }
}
