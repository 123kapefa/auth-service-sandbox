namespace AuthService.Contracts.Admin;

/// <summary>Приложение проекта — GET /auth/admin/apps.</summary>
/// <param name="Code">Код приложения (clientId с ролями).</param>
/// <param name="Name">Название.</param>
/// <param name="WebUrls">Адреса возврата после входа (схема и хост, без пути).</param>
/// <param name="DefaultRole">Роль по умолчанию — её получает каждый вошедший; null — нет.</param>
public sealed record ProjectAppResponse(string Code, string Name, IReadOnlyList<string> WebUrls, string? DefaultRole);

/// <summary>POST /auth/admin/apps — создать приложение.</summary>
/// <param name="Code">Код: строчная латиница, цифры и дефис, 2–40 знаков, с буквы.</param>
/// <param name="Name">Название — до 100 знаков.</param>
/// <param name="DefaultRole">Роль по умолчанию — до 63 знаков; не задана — приложение без неё.</param>
/// <param name="WebUrls">Адреса возврата — https (http — только localhost), не больше 5; можно пусто и задать позже.</param>
public sealed record CreateProjectAppRequest(string? Code, string? Name, string? DefaultRole, IReadOnlyList<string>? WebUrls);

/// <summary>PUT /auth/admin/apps/{code}/web — заменить адреса возврата целиком (от одного до пяти).</summary>
public sealed record SetProjectAppWebRequest(IReadOnlyList<string>? WebUrls);
