namespace AuthService.Contracts.Admin;

/// <summary>Право приложения.</summary>
/// <param name="Name">Имя: users.view, reports.export…</param>
/// <param name="Description">Описание для админки.</param>
/// <param name="Source">code — объявлено кодом сервиса (удалить нельзя), admin — создано в админке.</param>
/// <param name="StepUp">Итоговое подтверждение действия (17.5): none, recent, second-factor — максимум из объявленного кодом и выставленного админом.</param>
/// <param name="StepUpDeclared">Минимум, объявленный кодом приложения: ниже него итоговый уровень опустить нельзя.</param>
public sealed record PermissionResponse(string Name, string? Description, string? Source, string StepUp = "none", string StepUpDeclared = "none");

/// <summary>PUT /auth/admin/apps/{clientId}/permissions/{name}/step-up — уровень подтверждения права: none, recent или second-factor; не ниже объявленного кодом.</summary>
/// <param name="Level">Нужный итоговый уровень.</param>
public sealed record SetPermissionStepUpRequest(string? Level);

/// <summary>POST /auth/admin/apps/{clientId}/permissions — своё право: имя (через точку, латиница) и описание.</summary>
public sealed record CreatePermissionRequest(string? Name, string? Description);
