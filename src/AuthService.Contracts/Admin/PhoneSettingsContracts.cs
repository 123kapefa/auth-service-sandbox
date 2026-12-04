namespace AuthService.Contracts.Admin;

/// <summary>
/// Поле номера проекта — GET /auth/admin/phone-settings: страна по умолчанию. Разрешённые страны — не отдельная настройка, а страны кодов
/// проекта (GET /auth/admin/codes/settings, поле countries): в страну, куда код не уйдёт, номер не сменить, и поле номера её не предлагает.
/// </summary>
/// <param name="DefaultCountry">Страна по умолчанию, ISO (RU, BY…): какую страну поле номера предлагает первой. Если её нет среди разрешённых, на странице входа берётся первая из разрешённых.</param>
/// <param name="Countries">Страны, номера которых принимает проект (по странам кодов); пусто не бывает — без единой страны таблицы это вся таблица.</param>
/// <param name="Catalog">Вся таблица стран, из которой можно выбрать страну по умолчанию.</param>
public sealed record PhoneSettingsResponse(string DefaultCountry, IReadOnlyList<PhoneCountryResponse> Countries, IReadOnlyList<PhoneCountryResponse> Catalog);

/// <summary>Страна поля номера.</summary>
/// <param name="Code">ISO 3166-1 alpha-2.</param>
/// <param name="Name">Название по-русски.</param>
/// <param name="Dial">Код набора без «+».</param>
public sealed record PhoneCountryResponse(string Code, string Name, string Dial);

/// <summary>PUT /auth/admin/phone-settings — страна по умолчанию (ISO из таблицы стран).</summary>
public sealed record SetPhoneSettingsRequest(string? DefaultCountry);
