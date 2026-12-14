using System.Diagnostics;
using System.Text.Json;
using AuthService.Contracts.Auth;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Admin.UseCases.UserPhone;
using AuthService.Core.Features.Installation;
using AuthService.Domain.AuditLog;
using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PlatformAuth;
using SharedKernel;
using Validation;

namespace AuthService.Core.Features.FirstSetup;

/// <summary>
/// Создание первого админа проекта (16.1.1, ADR 0035). Порядок важен:
/// <list type="number">
/// <item>настройка открыта? нет — 404 (ничего не раскрываем);</item>
/// <item>запрос правильный по форме? — 400 (попытка кода не тратится на опечатку);</item>
/// <item>код подошёл? — расходует попытку; неверный, просроченный и исчерпанный лимит — один и тот же 403;</item>
/// <item>занять создание: настройка закрывается одним обновлением, два одновременных запроса с верным кодом создают одного админа;</item>
/// <item>админа всё ещё нет? (проверка по Keycloak) — есть: настройка закрыта навсегда, 404;</item>
/// <item>включить требование второго фактора для админов — не вышло: админ не создаётся (иначе он вошёл бы одним паролем);</item>
/// <item>создать человека, задать пароль, выдать роль админа проекта; сбой на любом шаге — созданный человек удаляется, настройка снова открыта.</item>
/// </list>
/// Пароль и код нигде не пишутся: ни в журнал действий, ни в логи, ни в метрики.
/// </summary>
public sealed partial class FirstSetupHandler(
    FirstSetupGate gate,
    FirstSetupAvailability availability,
    IIdentityAdmin identityAdmin,
    IProjectAdminSecondFactor secondFactor,
    IAuditLog audit,
    IValidator<FirstSetupRequest> validator,
    IOptions<JwtAuthenticationOptions> authentication,
    IOptions<InstallationOptions> installation,
    TimeProvider time,
    ILogger<FirstSetupHandler> logger)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>Настройка нужна: открыта в базе и админа ещё нет — страницу можно показывать (создание проверяет всё ещё раз).</summary>
    public Task<bool> IsOpenAsync(CancellationToken cancellationToken) => availability.IsNeededAsync(cancellationToken);

    /// <summary>Экземпляр входа сотрудников: первый админ здесь — главный админ установки (ADR 0039).</summary>
    public bool IsStaff => installation.Value.IsStaff;

    public async Task<Result<FirstSetupResponse, Error>> HandleAsync(FirstSetupRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await gate.IsOpenAsync(cancellationToken))
        {
            return FirstSetupErrors.Closed();
        }

        ValidationResult validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return validation.ToError();
        }

        FirstSetupAttempt attempt = await gate.CheckCodeAsync(request.Code, cancellationToken);
        switch (attempt)
        {
            case FirstSetupAttempt.Accepted:
                break;
            case FirstSetupAttempt.Closed:
                return FirstSetupErrors.Closed();
            default:
                return FirstSetupErrors.CodeRejected();
        }

        if (!await gate.TryClaimAsync(cancellationToken))
        {
            return FirstSetupErrors.Closed(); // второй запрос с верным кодом: создание уже занято
        }

        bool keepClosed = false;
        try
        {
            (Result<FirstSetupResponse, Error> created, bool closedForGood) = await CreateAsync(request, cancellationToken);
            keepClosed = created.IsSuccess || closedForGood;
            return created;
        }
        finally
        {
            if (!keepClosed)
            {
                // Отмена запроса не должна оставить настройку закрытой без админа: возврат — не по токену запроса.
                await gate.ReleaseAsync(CancellationToken.None);
            }
        }
    }

    /// <returns>Итог и «закрыто навсегда»: админ уже есть, настройку открывать обратно нельзя.</returns>
    private async Task<(Result<FirstSetupResponse, Error> Result, bool ClosedForGood)> CreateAsync(FirstSetupRequest request, CancellationToken cancellationToken)
    {
        string clientId = authentication.Value.Audience;
        Result<bool, Error> any = await ProjectAdmins.AnyAsync(identityAdmin, clientId, cancellationToken);
        if (any.IsFailure)
        {
            return (any.Error.Type == ErrorType.NOT_FOUND ? FirstSetupErrors.Closed() : any.Error, false);
        }

        if (any.Value)
        {
            // Админ уже есть (создан скриптом, пока код лежал в журнале): настройка не нужна, закрываем навсегда.
            await gate.CloseAsync(cancellationToken);
            LogAdminAlreadyExists(logger);
            return (FirstSetupErrors.Closed(), true);
        }

        // Требование второго фактора — до создания админа: не включилось, админа нет, а не админ с одним паролем.
        // Во входе сотрудников требование держит сам realm (настройка при первом входе — действие по умолчанию, второй фактор обязателен всегда).
        if (!IsStaff)
        {
            Result<AdminSecondFactorSettings, Error> factor = await secondFactor.SetAsync(new AdminSecondFactorSettings(true), cancellationToken);
            if (factor.IsFailure)
            {
                return (FirstSetupErrors.SecondFactorNotEnabled(factor.Error.Messages.Count > 0 ? factor.Error.Messages[0].Message : factor.Error.Type.ToString()), false);
            }
        }

        string email = request.Email!.Trim().ToLowerInvariant();
        bool hasPhone = PhoneNumbers.TryToLogin(request.Phone, out string phoneLogin);
        // Главного админа защищает отметка главного админа (ADR 0039), метка владельца ему не нужна.
        bool protectOwner = !IsStaff && (request.ProtectOwner ?? true);
        Dictionary<string, string> attributes = new(StringComparer.Ordinal) { ["active_mode"] = "admin" };
        if (hasPhone)
        {
            attributes["phone"] = PhoneNumbers.ToE164(phoneLogin);
        }

        if (IsStaff)
        {
            attributes[UserAttributes.MAIN_ADMIN] = "true";
        }

        if (protectOwner)
        {
            attributes[UserAttributes.OWNER] = UserAttributes.OWNER_PROTECTED;
        }

        string login = hasPhone ? phoneLogin : email;
        Result<Guid, Error> user = await identityAdmin.CreateUserAsync(new NewUser(login, email, true, attributes), cancellationToken);
        if (user.IsFailure)
        {
            return (user.Error.Type == ErrorType.CONFLICT ? FirstSetupErrors.ContactTaken() : user.Error, false);
        }

        Guid userId = user.Value;
        try
        {
            return await FinishAsync(userId, login, request.Password!, protectOwner, clientId, cancellationToken);
        }
        catch
        {
            // Исключение или отмена между созданием человека и выдачей роли: без отката он остался бы без пароля и роли и занял бы почту,
            // а повторная настройка упёрлась бы в «уже занято».
            await RollBackAsync(userId);
            throw;
        }
    }

    private async Task<(Result<FirstSetupResponse, Error> Result, bool ClosedForGood)> FinishAsync(
        Guid userId, string login, string passwordValue, bool protectOwner, string clientId, CancellationToken cancellationToken)
    {
        UnitResult<Error> password = await identityAdmin.SetPasswordAsync(userId, passwordValue, cancellationToken);
        if (password.IsFailure)
        {
            await RollBackAsync(userId);
            return (password.Error.Type == ErrorType.VALIDATION ? FirstSetupErrors.PasswordRejected() : password.Error, false);
        }

        UnitResult<Error> role = await identityAdmin.SetClientRolesAsync(userId, clientId, [ProjectAdmins.ADMIN_ROLE], [], cancellationToken);
        if (role.IsFailure)
        {
            await RollBackAsync(userId);
            return (role.Error, false);
        }

        await RecordAsync(userId, protectOwner);
        return (new FirstSetupResponse(userId, login, protectOwner), true);
    }

    /// <summary>Убрать созданного человека (сбой на следующем шаге): не по токену запроса, чтобы отмена не оставила «полуадмина».</summary>
    private async Task RollBackAsync(Guid userId)
    {
        UnitResult<Error> deleted = await identityAdmin.DeleteUserAsync(userId, CancellationToken.None);
        if (deleted.IsFailure)
        {
            LogRollBackFailed(logger, userId);
        }
    }

    /// <summary>Запись журнала «первый админ создан»: id, без почты, номера, пароля и кода. «По возможности», как весь журнал.</summary>
    private async Task RecordAsync(Guid userId, bool ownerProtected)
    {
        AuditEntry entry = AuditEntry.Create(
            time.GetUtcNow(),
            AuditActions.FIRST_ADMIN_CREATED,
            AuditActions.USER_OBJECT,
            userId,
            objectName: null,
            JsonSerializer.Serialize(new { ownerProtected, secondFactorRequired = true, mainAdmin = IsStaff }, _json),
            actorId: null,
            actorName: "Первичная настройка",
            actorRole: null,
            Activity.Current?.TraceId.ToString());
        try
        {
            await audit.RecordAsync(entry, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AuthMetrics.AuditWriteFailed();
            LogNotRecorded(logger, userId, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Первичная настройка: пока код лежал в журнале, в проекте появился админ; настройка закрыта.")]
    private static partial void LogAdminAlreadyExists(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Первичная настройка: не удалось удалить недосозданного админа {UserId}; удалите его в Keycloak вручную.")]
    private static partial void LogRollBackFailed(ILogger logger, Guid userId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Первичная настройка: запись журнала о первом админе {UserId} не сохранилась.")]
    private static partial void LogNotRecorded(ILogger logger, Guid userId, Exception exception);
}
