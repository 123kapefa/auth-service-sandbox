namespace AuthService.Domain.AuditLog;

/// <summary>Действия в журнале. Первые два — как в боевом сервисе.</summary>
public static class AuditActions
{
    public const string USER_RESTRICTION_CHANGED = "UserRestrictionChanged";
    public const string USER_ROLE_CHANGED = "UserRoleChanged";
    public const string USER_APP_ACCESS_CHANGED = "UserAppAccessChanged";
    public const string USER_LOGGED_OUT_EVERYWHERE = "UserLoggedOutEverywhere";
    public const string USER_PASSWORD_RESET_REQUESTED = "UserPasswordResetRequested";
    public const string USER_TWO_FACTOR_DISABLED = "UserTwoFactorDisabled";

    /// <summary>Человек выключил или включил способ входа (10.3); сделал сам — ActorId совпадает с ObjectId.</summary>
    public const string USER_SIGN_IN_METHOD_CHANGED = "UserSignInMethodChanged";

    /// <summary>Админ вернул способы входа по умолчанию.</summary>
    public const string USER_SIGN_IN_METHODS_RESET = "UserSignInMethodsReset";

    /// <summary>Человек отвязал внешний вход (Яндекс ID, Госуслуги) в кабинете.</summary>
    public const string USER_EXTERNAL_LOGIN_UNLINKED = "UserExternalLoginUnlinked";

    /// <summary>Человек выгрузил свои данные из кабинета (15.2); содержимого в записи нет.</summary>
    public const string USER_DATA_EXPORTED = "UserDataExported";

    /// <summary>Человек сам сменил номер (10.5) на странице Keycloak; запись — когда он вернулся в сервис.</summary>
    public const string USER_PHONE_CHANGED = "UserPhoneChanged";

    /// <summary>
    /// Удаление аккаунта самим человеком (15.3): запросил, отменил, аккаунт удалён, удаление остановлено (он последний админ приложения).
    /// В записях только id: ни телефона, ни почты.
    /// </summary>
    /// <summary>Первый админ проекта создан при первичной настройке (16.1.1).</summary>
    public const string FIRST_ADMIN_CREATED = "FirstAdminCreated";

    public const string ACCOUNT_DELETION_REQUESTED = "AccountDeletionRequested";

    public const string ACCOUNT_DELETION_CANCELLED = "AccountDeletionCancelled";
    public const string ACCOUNT_DELETED = "AccountDeleted";
    public const string ACCOUNT_DELETION_BLOCKED = "AccountDeletionBlocked";

    /// <summary>Действия, в подробностях которых лежат телефон или почта: при удалении аккаунта подробности стираются.</summary>
    public static readonly IReadOnlyList<string> WithPersonalDetails = [USER_PHONE_CHANGED, USER_PASSWORD_RESET_REQUESTED];

    public const string PERMISSION_CREATED = "PermissionCreated";
    public const string PERMISSION_DELETED = "PermissionDeleted";

    /// <summary>Уровень подтверждения действия (step-up, 17.5) права изменён: админом проекта или кодом приложения. В записи — старый и новый итоговый уровень.</summary>
    public const string PERMISSION_STEP_UP_CHANGED = "PermissionStepUpChanged";

    public const string ROLE_CREATED = "RoleCreated";
    public const string ROLE_UPDATED = "RoleUpdated";
    public const string ROLE_DELETED = "RoleDeleted";

    public const string SERVICE_KEY_ISSUED = "ServiceKeyIssued";
    public const string SERVICE_KEY_ROTATED = "ServiceKeyRotated";
    public const string SERVICE_KEY_REVOKED = "ServiceKeyRevoked";
    public const string SERVICE_KEY_PERMISSIONS_CHANGED = "ServiceKeyPermissionsChanged";

    /// <summary>Подписки сервисов на события пользователя и доступа (14.2).</summary>
    public const string SUBSCRIPTION_CREATED = "SubscriptionCreated";
    public const string SUBSCRIPTION_UPDATED = "SubscriptionUpdated";
    public const string SUBSCRIPTION_SECRET_ROTATED = "SubscriptionSecretRotated";
    public const string SUBSCRIPTION_DELETED = "SubscriptionDeleted";

    public const string PROJECT_BRANDING_CHANGED = "ProjectBrandingChanged";
    public const string APP_BRANDING_CHANGED = "AppBrandingChanged";

    public const string PROJECT_APP_CREATED = "ProjectAppCreated";
    public const string PROJECT_APP_WEB_CHANGED = "ProjectAppWebChanged";

    public const string PROJECT_EXTERNAL_LOGIN_CHANGED = "ProjectExternalLoginChanged";
    public const string PROJECT_EXTERNAL_LOGIN_CHECKED = "ProjectExternalLoginChecked";

    public const string PROJECT_CODES_CHANGED = "ProjectCodesChanged";
    public const string PROJECT_SIGN_IN_CHANGED = "ProjectSignInChanged";
    public const string PROJECT_CONSENT_CHANGED = "ProjectConsentChanged";
    public const string PROJECT_SECOND_FACTOR_CHANGED = "ProjectSecondFactorChanged";
    public const string PROJECT_PWNED_PASSWORDS_CHANGED = "ProjectPwnedPasswordsChanged";
    public const string PROJECT_PHONE_CHANGED = "ProjectPhoneChanged";

    /// <summary>Приглашение сотрудника (14.7): создано, отправлено заново, отозвано, принято. Объект — приглашение; токена ссылки в записи нет.</summary>
    public const string INVITATION_CREATED = "InvitationCreated";
    public const string INVITATION_RESENT = "InvitationResent";
    public const string INVITATION_REVOKED = "InvitationRevoked";
    public const string INVITATION_ACCEPTED = "InvitationAccepted";

    public const string USER_OBJECT = "user";
    public const string ROLE_OBJECT = "role";
    public const string PERMISSION_OBJECT = "permission";
    public const string SERVICE_OBJECT = "service";
    public const string SUBSCRIPTION_OBJECT = "subscription";
    public const string PROJECT_OBJECT = "project";
    public const string APP_OBJECT = "app";
    public const string INVITATION_OBJECT = "invitation";
}
