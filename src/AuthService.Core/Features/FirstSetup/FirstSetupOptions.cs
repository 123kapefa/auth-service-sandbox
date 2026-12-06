namespace AuthService.Core.Features.FirstSetup;

/// <summary>
/// Секция FirstSetup: первичная настройка (16.1.1, ADR 0035). Значения по умолчанию — боевые; менять нужно только для проверок на стенде.
/// </summary>
public sealed class FirstSetupOptions
{
    public const string SECTION_NAME = "FirstSetup";

    /// <summary>Выпускать ли одноразовый код, когда в проекте нет админа. false — первичной настройки нет (первого админа создаёт scripts/project/add-admin.py).</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// Выпускать код и в проекте, где уже есть люди, но нет админа с прямой ролью admin. По умолчанию — нет: такой проект — скорее установка, где админы получают роль
    /// через группу или составную роль, и уводить всех на страницу настройки при входе нельзя; первого админа тогда создаёт add-admin.py. Включают на стенде.
    /// </summary>
    public bool AllowWithExistingPeople { get; init; }

    /// <summary>Сколько часов действует код с выпуска (с каждого старта сервиса).</summary>
    public int CodeLifetimeHours { get; init; } = 24;

    /// <summary>Сколько проверок кода допускается с выпуска (верные тоже): потом до перезапуска даже верный код не принимается.</summary>
    public int MaxAttempts { get; init; } = 20;

    /// <summary>Секунд до следующей попытки найти Keycloak при старте (он может подняться позже сервиса).</summary>
    public int RetryEverySeconds { get; init; } = 15;

    /// <summary>Сколько раз пробовать при старте, прежде чем сдаться (режим настройки тогда не включается до следующего старта).</summary>
    public int MaxStartupAttempts { get; init; } = 40;

    public TimeSpan CodeLifetime => TimeSpan.FromHours(CodeLifetimeHours);
}
