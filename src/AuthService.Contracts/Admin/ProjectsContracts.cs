namespace AuthService.Contracts.Admin;

/// <summary>GET /auth/projects (только экземпляр входа сотрудников): проекты установки целиком, у всех вошедших сотрудников одинаково (ADR 0039).</summary>
/// <param name="Projects">Проекты в порядке настройки установки.</param>
public sealed record ProjectsResponse(IReadOnlyList<ProjectResponse> Projects);

/// <summary>Проект установки: код, название и адрес его админки. Прав человека в проекте список не отражает: «нет доступа» покажет сам проект.</summary>
public sealed record ProjectResponse(string Code, string Name, string Url);
