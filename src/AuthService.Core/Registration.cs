using AuthService.Core.Abstractions;
using AuthService.Core.Features.AccountDeletion;
using AuthService.Core.Features.Admin;
using AuthService.Core.Features.Admin.Catalog;
using AuthService.Core.Features.Admin.UseCases.AppAccess;
using AuthService.Core.Features.Admin.UseCases.AppUserRoles;
using AuthService.Core.Features.Admin.UseCases.AppUsers;
using AuthService.Core.Features.Admin.UseCases.BrandingSettings;
using AuthService.Core.Features.Admin.UseCases.ExternalLogin;
using AuthService.Core.Features.Admin.UseCases.ProjectApps;
using AuthService.Core.Features.Admin.UseCases.GetUser;
using AuthService.Core.Features.Admin.UseCases.GetUsers;
using AuthService.Core.Features.Admin.UseCases.Journal;
using AuthService.Core.Features.Admin.UseCases.Permissions;
using AuthService.Core.Features.Admin.UseCases.RoleCatalog;
using AuthService.Core.Features.Admin.UseCases.SetRestriction;
using AuthService.Core.Features.Admin.UseCases.ServiceKeys;
using AuthService.Core.Features.Admin.UseCases.SetRole;
using AuthService.Core.Features.Admin.UseCases.Subscriptions;
using AuthService.Core.Features.Admin.UseCases.Consent;
using AuthService.Core.Features.Admin.UseCases.SecondFactorSettings;
using AuthService.Core.Features.Admin.UseCases.PhoneSettings;
using AuthService.Core.Features.Admin.UseCases.PwnedPasswords;
using AuthService.Core.Features.Admin.UseCases.SignInCodes;
using AuthService.Core.Features.Admin.UseCases.UserCredentials;
using AuthService.Core.Features.Auth.Cookies;
using AuthService.Core.Features.Events;
using AuthService.Core.Features.Invitations;
using AuthService.Core.Features.Outbox;
using AuthService.Core.Features.NewDeviceNotices;
using AuthService.Core.Features.Retention;
using AuthService.Core.Features.Auth.UseCases.BackchannelLogout;
using AuthService.Core.Features.Auth.ReturnUrls;
using AuthService.Core.Features.Auth.UseCases.Callback;
using AuthService.Core.Features.Auth.UseCases.Login;
using AuthService.Core.Features.Auth.UseCases.Logout;
using AuthService.Core.Features.Auth.UseCases.Refresh;
using AuthService.Core.Features.Auth.UseCases.SwitchMode;
using AuthService.Core.Features.Security;
using AuthService.Core.Features.SignInMethods;
using AuthService.Core.Features.Services;
using FluentValidation;
using Framework.Endpoints;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace AuthService.Core;

/// <summary>Регистрация слоя Core: эндпоинты (IEndpoint), валидаторы, хендлеры сценариев и службы входа.</summary>
public static class Registration
{
    public static IServiceCollection AddCore(this IServiceCollection services, IConfiguration configuration)
    {
        RejectCookieDomain(configuration);
        services.AddEndpoints(typeof(Registration).Assembly);

        services.Configure<AuthCookieOptions>(configuration.GetSection(AuthCookieOptions.SECTION_NAME));
        services.Configure<ReturnUrlOptions>(configuration.GetSection(ReturnUrlOptions.SECTION_NAME));
        services.AddDataProtection();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<AuthCookieWriter>();
        services.AddSingleton<LoginStateStore>();
        services.AddSingleton<ReturnUrlValidator>();

        services.AddValidatorsFromAssembly(typeof(Registration).Assembly, includeInternalTypes: true);
        services.AddScoped<LoginHandler>();
        services.AddScoped<CallbackHandler>();
        services.AddScoped<RefreshHandler>();
        services.AddScoped<LogoutHandler>();
        services.AddScoped<BackchannelLogoutHandler>();
        services.AddScoped<SwitchModeHandler>();
        services.AddScoped<AdminModeOnLogin>();
        services.AddScoped<GetUsersHandler>();
        services.AddScoped<GetUserHandler>();
        services.AddScoped<SetRestrictionHandler>();
        services.AddScoped<SetRoleHandler>();
        services.AddScoped<AppAccessHandler>();
        services.AddScoped<AdminTargets>();
        services.AddScoped<AccessRevoker>();
        services.AddScoped<AccessChanges>();
        services.AddScoped<AdminAudit>();
        services.AddScoped<JournalHandler>();
        services.AddScoped<PermissionsHandler>();
        services.AddScoped<RolesHandler>();
        services.AddScoped<AppCatalog>();
        services.AddScoped<UserAppRoles>();
        services.AddScoped<OwnRights>();
        services.AddScoped<StaffOnlyRule>();
        services.AddScoped<Features.Colleagues.ColleagueAccountsHandler>();
        services.AddScoped<UserRolesHandler>();
        services.AddScoped<AppUsersHandler>();
        services.AddScoped<ManagedApps>();
        services.AddScoped<CredentialsHandler>();
        services.AddScoped<Features.Admin.UseCases.UserPhone.ChangePhoneHandler>();
        services.AddScoped<SignInMethodsHandler>();
        services.AddHostedService<PermissionCatalogSync>();
        services.Configure<OutboxOptions>(configuration.GetSection(OutboxOptions.SECTION_NAME));
        services.TryAddSingleton<IOutboxObserver, NoOutboxObserver>();
        services.AddHostedService<OutboxDispatcher>();
        services.Configure<EventsOptions>(configuration.GetSection(EventsOptions.SECTION_NAME));
        services.TryAddSingleton<IWebhookSender, WebhookSender>();
        services.AddSingleton<IOutboxHandler, WebhookOutboxHandler>();
        services.AddScoped<UserEvents>();
        services.AddScoped<SubscriptionsHandler>();
        services.AddHostedService<KeycloakEventsPoller>();
        services.AddScoped<SessionsHandler>();
        services.AddScoped<LoginDevices>();
        services.AddScoped<LoginDeviceRecorder>();
        services.AddOptions<NewDeviceNoticeOptions>().Bind(configuration.GetSection(NewDeviceNoticeOptions.SECTION_NAME)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<NewDeviceNoticeOptions>, NewDeviceNoticeOptionsValidator>();
        services.AddSingleton<NewDeviceNoticeDispatcher>();
        services.AddScoped<NewDeviceNotifier>();
        services.AddScoped<NotificationSettingsHandler>();
        services.AddScoped<Features.Phone.PhoneChangeRecorder>();
        services.AddScoped<LoginHistoryHandler>();
        services.AddScoped<Features.Me.DataExport.DataExportHandler>();
        services.AddScoped<ServiceKeysHandler>();
        services.AddScoped<ServiceUsersHandler>();
        services.AddScoped<AppCatalogHandler>();
        services.AddScoped<BrandingHandler>();
        services.AddScoped<AppBrandingHandler>();
        services.AddScoped<ProjectAppsHandler>();
        services.AddScoped<ExternalLoginHandler>();
        services.AddScoped<CodeSettingsHandler>();
        services.AddScoped<ProjectSignInHandler>();
        services.AddScoped<ConsentSettingsHandler>();
        services.AddScoped<SecondFactorSettingsHandler>();
        services.AddScoped<AdminSecondFactorRequirement>();
        services.AddScoped<PwnedPasswordSettingsHandler>();
        services.AddScoped<PhoneSettingsHandler>();
        services.Configure<InvitationOptions>(configuration.GetSection(InvitationOptions.SECTION_NAME));
        services.AddScoped<InvitationsHandler>();
        services.AddScoped<InvitationAcceptance>();
        services.Configure<AccountDeletionOptions>(configuration.GetSection(AccountDeletionOptions.SECTION_NAME));
        services.AddScoped<LastAdminCheck>();
        services.AddScoped<AccountDeletionAudit>();
        services.AddScoped<AccountDeletionHandler>();
        services.AddScoped<AccountDeletionProcessor>();
        services.AddHostedService<AccountDeletionWorker>();
        // Сроки хранения и фоновая очистка (15.4): значения проверяются при старте (отрицательный срок — сервис не запускается).
        services.AddOptions<RetentionOptions>().Bind(configuration.GetSection(RetentionOptions.SECTION_NAME)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<RetentionOptions>, RetentionOptionsValidator>();
        services.AddSingleton<RetentionState>();
        services.AddScoped<RetentionCleaner>();
        services.AddScoped<RetentionPolicyHandler>();
        services.AddHostedService<RetentionWorker>();
        // Установка и проекты (19.3, ADR 0039): роль экземпляра (проект или вход сотрудников) и список проектов.
        services.AddOptions<Features.Installation.InstallationOptions>().Bind(configuration.GetSection(Features.Installation.InstallationOptions.SECTION_NAME)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<Features.Installation.InstallationOptions>, Features.Installation.InstallationOptionsValidator>();
        // Первичная настройка (16.1.1, ADR 0035): пока в проекте нет админа — одноразовый код в журнале сервиса.
        services.AddOptions<Features.FirstSetup.FirstSetupOptions>().Bind(configuration.GetSection(Features.FirstSetup.FirstSetupOptions.SECTION_NAME)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<Features.FirstSetup.FirstSetupOptions>, Features.FirstSetup.FirstSetupOptionsValidator>();
        services.AddMemoryCache();
        services.AddScoped<Features.FirstSetup.FirstSetupGate>();
        services.AddScoped<Features.FirstSetup.FirstSetupAvailability>();
        services.AddScoped<Features.FirstSetup.FirstSetupHandler>();
        services.AddHostedService<Features.FirstSetup.FirstSetupInitializer>();

        return services;
    }

    // Cookies:Domain убран (задача 12.1): с родительским доменом токены ушли бы на все поддомены проекта. Молча игнорировать
    // нельзя — оператор решил бы, что общий вход по cookie работает, — поэтому сервис не стартует и объясняет, что делать.
    private static void RejectCookieDomain(IConfiguration configuration)
    {
        if (!string.IsNullOrWhiteSpace(configuration[AuthCookieOptions.SECTION_NAME + ":Domain"]))
        {
            throw new InvalidOperationException(
                "Cookies:Domain больше не поддерживается: cookie с токенами только для хоста сервиса входа, иначе любое приложение "
                + "на поддомене получило бы сессию человека. Уберите Cookies__Domain (AUTH_COOKIES_DOMAIN); приложениям проекта — "
                + "вход по PKCE (/sdk/platform-login.js) и токен в заголовке Authorization.");
        }
    }
}
