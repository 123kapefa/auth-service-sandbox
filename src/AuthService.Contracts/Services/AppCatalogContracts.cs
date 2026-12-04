namespace AuthService.Contracts.Services;

/// <summary>
/// PUT /auth/services/catalog — каталог приложения из его кода: права, которые код проверяет, и стартовые роли.
/// Присылает сервис приложения своим ключом (право service.catalog.declare) при каждом старте; повтор безопасен.
/// </summary>
/// <param name="Permissions">Права, которые проверяет код приложения (RequirePermissions).</param>
/// <param name="Roles">Встроенные роли — стартовый набор прав; дальше их составом управляет админ.</param>
public sealed record DeclareCatalogRequest(IReadOnlyList<DeclaredPermission>? Permissions, IReadOnlyList<DeclaredRole>? Roles);

/// <param name="Name">Имя права: части через точку, строчная латиница (orders.view).</param>
/// <param name="Description">Что даёт право — так его видит админ.</param>
/// <param name="StepUp">
/// Минимальное подтверждение для действия (17.5): none (по умолчанию), recent — повторный вход не старше N минут,
/// second-factor — то же и второй фактор (<see cref="StepUpLevels"/>). Админ проекта может только усилить, не ослабить.
/// </param>
public sealed record DeclaredPermission(string? Name, string? Description, string? StepUp = null);

/// <summary>
/// Уровни подтверждения действия (step-up, ADR 0031) — значения в каталоге, в админке и в claim step_up токена.
/// </summary>
public static class StepUpLevels
{
    /// <summary>Подтверждение не требуется.</summary>
    public const string NONE = "none";

    /// <summary>Повторный вход не старше N минут (StepUp:RecentMinutes, по умолчанию 5).</summary>
    public const string RECENT = "recent";

    /// <summary>Повторный вход не старше N минут и второй фактор в этом входе.</summary>
    public const string SECOND_FACTOR = "second-factor";

    private static readonly string[] _order = [NONE, RECENT, SECOND_FACTOR];

    /// <summary>Допустимое значение: none, recent, second-factor.</summary>
    public static bool IsValid(string? level) => level is not null && Array.IndexOf(_order, level) >= 0;

    /// <summary>Порядок строгости: none &lt; recent &lt; second-factor; пусто и неизвестное — как none.</summary>
    public static int Rank(string? level) => Math.Max(Array.IndexOf(_order, level), 0);

    /// <summary>Пусто или неизвестное — none.</summary>
    public static string Normalize(string? level) => _order[Rank(level)];

    /// <summary>Строже из двух уровней.</summary>
    public static string Max(string? first, string? second) => Rank(first) >= Rank(second) ? Normalize(first) : Normalize(second);
}

/// <param name="Name">Имя роли (режима): строчная латиница, цифры, дефис (customer, manager).</param>
/// <param name="Description">Кто это — так роль видит админ.</param>
/// <param name="Permissions">Права роли при создании: объявленные в этом же каталоге или уже заведённые в приложении.</param>
public sealed record DeclaredRole(string? Name, string? Description, IReadOnlyList<string>? Permissions);

/// <summary>Что сделал сервис входа с каталогом: создал, обновил, оставил как есть.</summary>
/// <param name="App">Приложение (client_id), в которое записан каталог.</param>
/// <param name="CreatedPermissions">Права, которых не было, — созданы.</param>
/// <param name="UpdatedPermissions">Права, у которых сменилось описание или которые были заведены в админке, — теперь из кода.</param>
/// <param name="CreatedRoles">Роли, которых не было (или пустые из add-app.py), — созданы с объявленным составом.</param>
/// <param name="KeptRoles">Роли, уже заведённые кодом или админом, — не тронуты: их составом управляет админ.</param>
/// <param name="Orphans">Права «из кода», которых больше нет в каталоге, — оставлены (могут быть в ролях).</param>
public sealed record DeclareCatalogResponse(
    string App,
    IReadOnlyList<string> CreatedPermissions,
    IReadOnlyList<string> UpdatedPermissions,
    IReadOnlyList<string> CreatedRoles,
    IReadOnlyList<string> KeptRoles,
    IReadOnlyList<string> Orphans);
