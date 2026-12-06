using AuthService.Core.Abstractions;
using AuthService.Domain.FirstSetup;
using Microsoft.Extensions.Options;

namespace AuthService.Core.Features.FirstSetup;

/// <summary>
/// Дверь первичной настройки (ADR 0035): открыта ли настройка и подходит ли введённый код. Состояние в базе, поэтому все экземпляры сервиса
/// видят одно и то же. Любой отказ снаружи выглядит одинаково (404 у закрытой настройки, 403 у неверного кода) — какой именно, знает только метрика.
/// </summary>
public sealed class FirstSetupGate(IFirstSetupStore store, IOptions<FirstSetupOptions> options, TimeProvider time)
{
    /// <summary>Настройка открыта: код выпущен, не закрыт и не просрочен.</summary>
    public Task<bool> IsOpenAsync(CancellationToken cancellationToken) => store.IsOpenAsync(time.GetUtcNow(), cancellationToken);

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
    public Task<bool> TryClaimAsync(CancellationToken cancellationToken) => store.TryClaimAsync(time.GetUtcNow(), cancellationToken);

    /// <summary>Вернуть занятую настройку: создать админа не вышло, попробовать снова можно.</summary>
    public Task ReleaseAsync(CancellationToken cancellationToken) => store.ReleaseAsync(cancellationToken);

    /// <summary>Закрыть настройку: админ создан.</summary>
    public Task CloseAsync(CancellationToken cancellationToken) => store.CloseAsync(time.GetUtcNow(), cancellationToken);
}
