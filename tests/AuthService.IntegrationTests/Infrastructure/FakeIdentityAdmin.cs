using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using AuthService.Core.Abstractions;
using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>Подставной Admin API: пользователи, которых завёл тест, и запись того, что сервис менял.</summary>
public sealed class FakeIdentityAdmin : IIdentityAdmin
{
    /// <summary>Приложение сервиса (audience): роли пользователя в нём — ClientRoles.</summary>
    public const string SERVICE_APP = "sandbox-api";

    /// <summary>Второе демо-приложение со своими правами и ролями.</summary>
    public const string MANAGER_1C = "manager-1c";

    /// <summary>Приложения проекта: клиенты с ролью access-denied.</summary>
    public static readonly string[] Apps = ["sandbox-bff"]; // кабинет Keycloak (account-console) закрыт — не приложение

    private readonly ConcurrentDictionary<Guid, Account> _accounts = new();

    /// <summary>Состав ролей: «clientId/роль» → имена ролей (прав) в составе.</summary>
    private readonly ConcurrentDictionary<string, HashSet<string>> _composites = new(StringComparer.Ordinal);

    /// <summary>Роли клиентов приложений: clientId → имя → роль.</summary>
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, AppRole>> _appRoles = new(StringComparer.Ordinal);

    /// <summary>Записанные атрибуты (удаления — со значением null).</summary>
    public Collection<(Guid UserId, string Name, string? Value)> AttributeChanges { get; } = [];

    /// <summary>Выданные и снятые роли клиента: (пользователь, выдать, снять).</summary>
    public Collection<(Guid UserId, string[] Grant, string[] Revoke)> RoleChanges { get; } = [];

    /// <summary>Сессии пользователей: id сессии → (пользователь, приложения).</summary>
    private readonly ConcurrentDictionary<string, (Guid UserId, string[] Apps)> _sessions = new(StringComparer.Ordinal);

    /// <summary>События входа «Keycloak», новые сверху.</summary>
    public Collection<LoginEvent> LoginEvents { get; } = [];

    /// <summary>События администрирования «Keycloak» (admin-events), новые сверху.</summary>
    public Collection<AdminEvent> AdminEvents { get; } = [];

    /// <summary>Чтение журнала событий «Keycloak» падает (недоступен).</summary>
    public bool EventsUnavailable { get; set; }

    /// <summary>Список людей с ролью приложения не читается (Keycloak не ответил): первичная настройка при старте повторяет попытку.</summary>
    public bool RoleUsersUnavailable { get; set; }

    /// <summary>Поиск людей не отвечает (проверка «в проекте есть люди» при старте первичной настройки).</summary>
    public bool PeopleSearchUnavailable { get; set; }

    /// <summary>Настройки хранения событий входа realm (как в песочнице: включено, 30 дней).</summary>
    public LoginEventsSettings LoginEventsSettings { get; set; } = new(true, 2592000);

    /// <summary>У кого включена 2FA (OTP и коды восстановления).</summary>
    private readonly ConcurrentDictionary<Guid, bool> _twoFactor = new();

    /// <summary>Подробные учётные данные для кабинета (кроме пароля — он от hasPassword).</summary>
    private readonly ConcurrentDictionary<Guid, List<UserCredential>> _credentials = new();

    /// <summary>Письма Keycloak с действиями: (пользователь, действия, срок ссылки).</summary>
    public Collection<(Guid UserId, string[] Actions, TimeSpan Lifespan)> ActionEmails { get; } = [];

    /// <summary>Привязанные внешние входы: пользователь → алиасы провайдеров.</summary>
    private readonly ConcurrentDictionary<Guid, string[]> _linked = new();

    /// <summary>Какие внешние входы сервис отвязал: (пользователь, провайдер).</summary>
    public Collection<(Guid UserId, string Provider)> Unlinked { get; } = [];

    /// <summary>Новый логин, который записал сервис: (пользователь, логин).</summary>
    public Collection<(Guid UserId, string Username)> UsernameChanges { get; } = [];

    /// <summary>Какие сессии сервис завершил по одной.</summary>
    public Collection<string> DeletedSessions { get; } = [];

    /// <summary>У кого сервис завершил все сессии.</summary>
    public Collection<Guid> Logouts { get; } = [];

    /// <summary>С какими параметрами сервис искал пользователей.</summary>
    public Collection<(string? Search, int First, int Max)> Searches { get; } = [];

    /// <summary>Пользователь в «Keycloak»: роли клиента sandbox-api (без customer — он по умолчанию у всех).</summary>
    public void Add(
        TestUser user,
        IReadOnlyList<string>? clientRoles = null,
        bool enabled = true,
        bool hasPassword = true,
        string? email = null,
        bool emailVerified = false,
        bool ownerProtected = false)
    {
        ArgumentNullException.ThrowIfNull(user);
        _accounts[user.Id] = new Account(
            new IdentityUser(user.Id, user.Phone.TrimStart('+'), email, user.Phone, user.ActiveMode, enabled, DateTimeOffset.UtcNow,
                EmailVerified: emailVerified, OwnerProtected: ownerProtected),
            clientRoles ?? user.Roles,
            hasPassword,
            []);
    }

    /// <summary>Когда аккаунт создан (по умолчанию — только что): «дремлющий» аккаунт — создан давно.</summary>
    public void SetCreatedAt(TestUser user, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(user);
        _accounts[user.Id] = _accounts[user.Id] with { User = _accounts[user.Id].User with { CreatedAt = createdAt } };
    }

    /// <summary>Режим ещё не выбирали: в «Keycloak» нет атрибута active_mode (так выглядит приглашённый админ после первого входа).</summary>
    public void ForgetActiveMode(TestUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        _accounts[user.Id] = _accounts[user.Id] with { User = _accounts[user.Id].User with { ActiveMode = null } };
    }

    /// <summary>Учётка сервиса проекта (клиент с ключом доступа) — как service-account-… в Keycloak.</summary>
    public void AddServiceAccount(Guid id, string clientId) =>
        _accounts[id] = new Account(
            new IdentityUser(id, "service-account-" + clientId, null, null, null, true, DateTimeOffset.UtcNow),
            [],
            false,
            []);

    /// <summary>Роли пользователя в другом приложении (например, «Менеджер 1С»).</summary>
    public void SetAppRoles(TestUser user, string clientId, params string[] roles)
    {
        ArgumentNullException.ThrowIfNull(user);
        _accounts[user.Id] = _accounts[user.Id].WithRolesIn(clientId, roles);
    }

    /// <summary>Включить пользователю 2FA (как приложение-аутентификатор и коды восстановления).</summary>
    public void EnableTwoFactor(TestUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        _twoFactor[user.Id] = true;
    }

    /// <summary>Учётные данные пользователя для кабинета: приложение-аутентификатор, ключ доступа, коды.</summary>
    public void AddCredential(TestUser user, UserCredential credential)
    {
        ArgumentNullException.ThrowIfNull(user);
        _credentials.GetOrAdd(user.Id, _ => []).Add(credential);
    }

    /// <summary>Почта пользователя.</summary>
    public void SetEmail(TestUser user, string email)
    {
        ArgumentNullException.ThrowIfNull(user);
        _accounts[user.Id] = _accounts[user.Id] with { User = _accounts[user.Id].User with { Email = email } };
    }

    /// <summary>Почта пользователя подтверждена или нет.</summary>
    public void SetEmailVerified(TestUser user, bool verified)
    {
        ArgumentNullException.ThrowIfNull(user);
        _accounts[user.Id] = _accounts[user.Id] with { User = _accounts[user.Id].User with { EmailVerified = verified } };
    }

    /// <summary>Подтверждённые адрес и номер рабочего аккаунта, как их кладёт в аккаунт проекта синхронизация провайдера staff (19.6).</summary>
    public void SetStaffContacts(TestUser user, string? email = null, bool emailVerified = false, string? phone = null)
    {
        ArgumentNullException.ThrowIfNull(user);
        Account account = _accounts[user.Id];
        _accounts[user.Id] = account with { User = account.User with { StaffEmail = email, StaffEmailVerified = emailVerified, StaffPhone = phone } };
    }

    /// <summary>Привязать пользователю внешний вход (yandex, esia).</summary>
    public void Link(TestUser user, params string[] providers)
    {
        ArgumentNullException.ThrowIfNull(user);
        _linked[user.Id] = providers;
    }

    /// <summary>Выключенные способы входа — как их записал бы сервис.</summary>
    public void SetDisabledSignInMethods(TestUser user, string? value)
    {
        ArgumentNullException.ThrowIfNull(user);
        _accounts[user.Id] = _accounts[user.Id] with { User = _accounts[user.Id].User with { DisabledSignInMethods = value } };
    }

    /// <summary>Человек сменил номер на странице Keycloak (атрибуты phone_changed_at и phone_previous, новый phone).</summary>
    public void SetPhoneChanged(TestUser user, string previous, string phone, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(user);
        _accounts[user.Id] = _accounts[user.Id] with
        {
            User = _accounts[user.Id].User with { Phone = phone, PreviousPhone = previous, PhoneChangedAt = at },
        };
    }

    /// <summary>Человек согласился на обработку данных (атрибуты platform.consent.* пишет плагин).</summary>
    public void SetConsent(TestUser user, string version, DateTimeOffset at, string channel)
    {
        ArgumentNullException.ThrowIfNull(user);
        _accounts[user.Id] = _accounts[user.Id] with
        {
            User = _accounts[user.Id].User with { ConsentVersion = version, ConsentAt = at, ConsentChannel = channel },
        };
    }

    /// <summary>Что вернёт завершение сессий (LogoutUserAsync) вместо успеха.</summary>
    public Error? LogoutFailure { get; set; }

    /// <summary>Что вернёт запись пользователя с новым логином (UpdateUserAsync) вместо успеха — например, 409 от Keycloak.</summary>
    public Error? UsernameUpdateFailure { get; set; }

    /// <summary>Запись роли с новой версией токенов (AccessChanges.RoleChangedAsync) отвечает ошибкой; обычная запись роли проходит.</summary>
    public bool RoleVersionBumpFails { get; set; }

    public void Reset()
    {
        RoleVersionBumpFails = false;
        LogoutFailure = null;
        UsernameUpdateFailure = null;
        _accounts.Clear();
        _linked.Clear();
        Unlinked.Clear();
        _twoFactor.Clear();
        _credentials.Clear();
        ActionEmails.Clear();
        SeedAppRoles();
        AttributeChanges.Clear();
        UsernameChanges.Clear();
        Logouts.Clear();
        DeletedUsers.Clear();
        DeleteUnavailable = false;
        DeleteDelay = TimeSpan.Zero;
        OnClientsRead = null;
        DeletedSessions.Clear();
        LoginEvents.Clear();
        AdminEvents.Clear();
        EventsUnavailable = false;
        RoleUsersUnavailable = false;
        PeopleSearchUnavailable = false;
        CreateUnavailable = false;
        SetPasswordThrows = false;
        Passwords.Clear();
        CreatedAttributes.Clear();
        RejectedPasswords.Clear();
        LoginEventsSettings = new LoginEventsSettings(true, 2592000);
        _sessions.Clear();
        RoleChanges.Clear();
        Searches.Clear();
    }

    public Task<Result<IdentityUser, Error>> GetUserAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(_accounts.TryGetValue(userId, out Account? account)
            ? Result.Success<IdentityUser, Error>(account.User)
            : IdentityProviderErrors.UserNotFound());

    // Как search Admin API Keycloak: подстрока в логине или почте, по логину по возрастанию.
    public Task<Result<IReadOnlyList<IdentityUser>, Error>> SearchUsersAsync(string? search, int first, int max, CancellationToken cancellationToken)
    {
        Searches.Add((search, first, max));
        if (PeopleSearchUnavailable)
        {
            return Task.FromResult(Result.Failure<IReadOnlyList<IdentityUser>, Error>(IdentityProviderErrors.Unavailable()));
        }

        IReadOnlyList<IdentityUser> users =
        [
            .. _accounts.Values
                .Select(account => account.User)
                .Where(user => search is null
                    || user.Username.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || (user.Email?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false))
                .OrderBy(user => user.Username, StringComparer.Ordinal)
                .Skip(first)
                .Take(max),
        ];
        return Task.FromResult(Result.Success<IReadOnlyList<IdentityUser>, Error>(users));
    }

    public Task<Result<IdentityUser?, Error>> FindUserExactAsync(string login, CancellationToken cancellationToken)
    {
        IdentityUser? user = _accounts.Values
            .Select(account => account.User)
            .FirstOrDefault(found => string.Equals(found.Username, login, StringComparison.OrdinalIgnoreCase)
                || string.Equals(found.Email, login, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(Result.Success<IdentityUser?, Error>(user));
    }

    // Как в Keycloak: логин-номер (точно) или атрибут phone с «+» и цифрами.
    public Task<Result<IReadOnlyList<IdentityUser>, Error>> FindUsersByPhoneAsync(string login, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success<IReadOnlyList<IdentityUser>, Error>(
        [
            .. _accounts.Values
                .Select(account => account.User)
                .Where(user => string.Equals(user.Username, login, StringComparison.Ordinal)
                    || string.Equals(user.Phone, "+" + login, StringComparison.Ordinal)),
        ]));

    public Task<Result<IReadOnlyList<IdentityUser>, Error>> GetRoleUsersAsync(
        string clientId,
        string roleName,
        int first,
        int max,
        CancellationToken cancellationToken)
    {
        if (RoleUsersUnavailable)
        {
            return Task.FromResult(Result.Failure<IReadOnlyList<IdentityUser>, Error>(IdentityProviderErrors.Unavailable()));
        }

        if (!_appRoles.ContainsKey(clientId))
        {
            return Task.FromResult(Result.Failure<IReadOnlyList<IdentityUser>, Error>(IdentityProviderErrors.AppNotFound()));
        }

        IReadOnlyList<IdentityUser> users =
        [
            .. _accounts.Values
                .Where(account => account.RolesIn(clientId).Contains(roleName, StringComparer.Ordinal))
                .Select(account => account.User)
                .OrderBy(user => user.Username, StringComparer.Ordinal)
                .Skip(first)
                .Take(max),
        ];
        return Task.FromResult(Result.Success<IReadOnlyList<IdentityUser>, Error>(users));
    }

    // Как FGAP v2: учётка видит клиенты приложений и клиенты входа.
    /// <summary>Вызывается в начале чтения списка приложений — первого шага проверки «последний админ» (тесту нужно «долгая проверка, за это время…»).</summary>
    public Func<Task>? OnClientsRead { get; set; }

    public async Task<Result<IReadOnlyList<ClientInfo>, Error>> GetClientsAsync(CancellationToken cancellationToken)
    {
        if (OnClientsRead is { } hook)
        {
            await hook();
        }

        return Result.Success<IReadOnlyList<ClientInfo>, Error>(
            [.. _appRoles.Keys.Order(StringComparer.Ordinal).Select(clientId => new ClientInfo(clientId, $"Приложение {clientId}"))]);
    }

    public Task<Result<IReadOnlyList<string>, Error>> GetClientRolesAsync(Guid userId, string clientId, CancellationToken cancellationToken) =>
        Task.FromResult(_accounts.TryGetValue(userId, out Account? account)
            ? Result.Success<IReadOnlyList<string>, Error>(
                account.DeniedApps.Contains(clientId) ? [.. account.RolesIn(clientId), AppRoles.ACCESS_DENIED] : account.RolesIn(clientId))
            : IdentityProviderErrors.UserNotFound());

    // Как в realm: customer — роль по умолчанию, плюс права в составе ролей.
    public Task<Result<IReadOnlyList<string>, Error>> GetEffectiveClientRolesAsync(Guid userId, string clientId, CancellationToken cancellationToken)
    {
        if (!_appRoles.ContainsKey(clientId))
        {
            return Task.FromResult(Result.Failure<IReadOnlyList<string>, Error>(IdentityProviderErrors.AppNotFound()));
        }

        if (!_accounts.TryGetValue(userId, out Account? account))
        {
            return Task.FromResult(Result.Failure<IReadOnlyList<string>, Error>(IdentityProviderErrors.UserNotFound()));
        }

        string[] roles = [.. DefaultRolesOf(clientId).Union(account.RolesIn(clientId), StringComparer.Ordinal)];
        IReadOnlyList<string> effective = [.. roles.Union(roles.SelectMany(role => CompositesOf(clientId, role)), StringComparer.Ordinal)];
        return Task.FromResult(Result.Success<IReadOnlyList<string>, Error>(effective));
    }

    /// <summary>Роли по умолчанию приложения: у sandbox-api — customer.</summary>
    private static string[] DefaultRolesOf(string clientId) =>
        string.Equals(clientId, SERVICE_APP, StringComparison.Ordinal) ? ["customer"] : [];

    public Task<Result<IReadOnlyList<string>, Error>> GetCredentialTypesAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (!_accounts.TryGetValue(userId, out Account? account))
        {
            return Task.FromResult(Result.Failure<IReadOnlyList<string>, Error>(IdentityProviderErrors.UserNotFound()));
        }

        List<string> types = account.HasPassword ? [Credentials.PASSWORD] : [];
        if (_twoFactor.ContainsKey(userId))
        {
            types.AddRange(Credentials.TwoFactor);
        }

        return Task.FromResult(Result.Success<IReadOnlyList<string>, Error>(types));
    }

    public Task<Result<IReadOnlyList<UserCredential>, Error>> GetCredentialsAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (!_accounts.TryGetValue(userId, out Account? account))
        {
            return Task.FromResult(Result.Failure<IReadOnlyList<UserCredential>, Error>(IdentityProviderErrors.UserNotFound()));
        }

        List<UserCredential> credentials = account.HasPassword
            ? [new UserCredential("password-" + userId, Credentials.PASSWORD, null, DateTimeOffset.UnixEpoch)]
            : [];
        credentials.AddRange(_credentials.TryGetValue(userId, out List<UserCredential>? added) ? added : []);
        // EnableTwoFactor — как в Keycloak: приложение-аутентификатор и коды восстановления, если их не добавили руками.
        if (_twoFactor.ContainsKey(userId))
        {
            foreach (string type in Credentials.TwoFactor.Where(type => !credentials.Exists(credential => credential.Type == type)))
            {
                credentials.Add(new UserCredential(type + "-" + userId, type, null, DateTimeOffset.UnixEpoch));
            }
        }

        return Task.FromResult(Result.Success<IReadOnlyList<UserCredential>, Error>(credentials));
    }

    public Task<Result<int, Error>> RemoveCredentialsAsync(Guid userId, IReadOnlyCollection<string> types, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(types);
        int removed = types.Contains(Credentials.OTP) && _twoFactor.TryRemove(userId, out _) ? Credentials.TwoFactor.Count : 0;
        return Task.FromResult(Result.Success<int, Error>(removed));
    }

    public Task<UnitResult<Error>> SendActionsEmailAsync(
        Guid userId,
        IReadOnlyCollection<string> actions,
        TimeSpan lifespan,
        CancellationToken cancellationToken)
    {
        ActionEmails.Add((userId, [.. actions], lifespan));
        return Task.FromResult(UnitResult.Success<Error>());
    }

    public Task<Result<bool, Error>> HasPasswordAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(_accounts.TryGetValue(userId, out Account? account)
            ? Result.Success<bool, Error>(account.HasPassword)
            : IdentityProviderErrors.UserNotFound());

    public Task<UnitResult<Error>> UpdateUserAsync(Guid userId, UserChanges changes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (!_accounts.TryGetValue(userId, out Account? account))
        {
            return Task.FromResult(UnitResult.Failure(IdentityProviderErrors.UserNotFound()));
        }

        if (changes.Username is not null && UsernameUpdateFailure is not null)
        {
            return Task.FromResult(UnitResult.Failure(UsernameUpdateFailure));
        }

        if (changes.Username is not null)
        {
            UsernameChanges.Add((userId, changes.Username));
        }

        IdentityUser user = account.User with { Enabled = changes.Enabled ?? account.User.Enabled, Username = changes.Username ?? account.User.Username };
        foreach ((string name, string? value) in changes.Attributes)
        {
            AttributeChanges.Add((userId, name, value));
            user = name switch
            {
                UserAttributes.RESTRICTION_REASON => user with { RestrictionReason = value },
                UserAttributes.RESTRICTED_AT => user with { RestrictedAt = value is null ? null : DateTimeOffset.Parse(value, CultureInfo.InvariantCulture) },
                "active_mode" => user with { ActiveMode = value },
                UserAttributes.DISABLED_SIGN_IN_METHODS => user with { DisabledSignInMethods = value },
                "phone" => user with { Phone = value },
                UserAttributes.NEW_DEVICE_NOTICES => user with { NewDeviceNoticesOff = string.Equals(value, UserAttributes.NEW_DEVICE_NOTICES_OFF, StringComparison.Ordinal) },
                UserAttributes.PHONE_CHANGED_AT => user with { PhoneChangedAt = value is null ? null : DateTimeOffset.Parse(value, CultureInfo.InvariantCulture) },
                UserAttributes.PHONE_PREVIOUS => user with { PreviousPhone = value },
                _ when name.StartsWith(UserAttributes.APP_MODE_PREFIX, StringComparison.Ordinal) => user with
                {
                    AppModes = WithMode(user.AppModes, name[UserAttributes.APP_MODE_PREFIX.Length..], value),
                },
                _ => user,
            };
        }

        _accounts[userId] = account with { User = user };
        return Task.FromResult(UnitResult.Success<Error>());
    }

    private static Dictionary<string, string> WithMode(IReadOnlyDictionary<string, string>? modes, string clientId, string? mode)
    {
        Dictionary<string, string> result = new(modes ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        if (mode is null)
        {
            result.Remove(clientId);
        }
        else
        {
            result[clientId] = mode;
        }

        return result;
    }

    /// <summary>Как в realm: у sandbox-api встроенные роли; права заводит сверка каталога; у клиентов входа — access-denied.</summary>
    public void SeedAppRoles()
    {
        _appRoles.Clear();
        _composites.Clear();
        _appRoles["sandbox-api"] = new(StringComparer.Ordinal);
        _composites["sandbox-api/customer"] = ["profile.view"];
        _composites["sandbox-api/manager"] = ["profile.view", "users.view", "users.block"];
        _composites["sandbox-api/admin"] =
            ["profile.view", "users.view", "users.block", "users.roles.manage", "users.sessions.manage", "users.credentials.manage", "users.phone.change", "audit.view", "roles.manage", "invitations.manage"];
        foreach (string role in new[] { "customer", "manager", "admin" })
        {
            _appRoles["sandbox-api"][role] = new AppRole(Guid.NewGuid(), role, role, AppRoleKinds.ROLE, null, true);
        }

        // «Менеджер 1С»: свои права и роли, admin — с управлением ролями приложения.
        _appRoles[MANAGER_1C] = new(StringComparer.Ordinal);
        foreach (string permission in new[] { "orders.view", "orders.edit", "reports.view", "users.roles.manage", "roles.manage", "users.block", "audit.view", "invitations.manage" })
        {
            _appRoles[MANAGER_1C][permission] = new AppRole(Guid.NewGuid(), permission, permission, AppRoleKinds.PERMISSION, AppRoleKinds.SOURCE_CODE, false);
        }

        foreach ((string role, string[] permissions) in new[]
        {
            ("operator", new[] { "orders.view", "orders.edit" }),
            ("accountant", new[] { "orders.view", "reports.view" }),
            ("admin", new[] { "orders.view", "orders.edit", "reports.view", "users.roles.manage", "roles.manage", "users.block", "audit.view", "invitations.manage" }),
        })
        {
            _appRoles[MANAGER_1C][role] = new AppRole(Guid.NewGuid(), role, role, AppRoleKinds.ROLE, null, true);
            _composites[$"{MANAGER_1C}/{role}"] = [.. permissions];
        }

        _appRoles[MANAGER_1C][AppRoles.ACCESS_DENIED] = new AppRole(Guid.NewGuid(), AppRoles.ACCESS_DENIED, null, AppRoleKinds.ROLE, null, false);

        foreach (string app in Apps)
        {
            _appRoles[app] = new(StringComparer.Ordinal) { [AppRoles.ACCESS_DENIED] = new AppRole(Guid.NewGuid(), AppRoles.ACCESS_DENIED, null, AppRoleKinds.ROLE, null, false) };
        }
    }

    public IReadOnlyCollection<AppRole> AppRolesOf(string clientId) => [.. _appRoles[clientId].Values];

    /// <summary>Своя роль приложения с правами (как созданная через админку).</summary>
    public void AddAppRole(string clientId, string name, params string[] permissions)
    {
        _appRoles.GetOrAdd(clientId, _ => new(StringComparer.Ordinal))[name] =
            new AppRole(Guid.NewGuid(), name, name, AppRoleKinds.ROLE, AppRoleKinds.SOURCE_ADMIN, false);
        _composites[$"{clientId}/{name}"] = [.. permissions];
    }

    /// <summary>Приложение, как его заводит add-app.py: access-denied и пустая роль по умолчанию (без source).</summary>
    public void AddApp(string clientId, string? defaultRole = null)
    {
        ConcurrentDictionary<string, AppRole> roles = new(StringComparer.Ordinal)
        {
            [AppRoles.ACCESS_DENIED] = new AppRole(Guid.NewGuid(), AppRoles.ACCESS_DENIED, null, AppRoleKinds.ROLE, null, false),
        };
        if (defaultRole is not null)
        {
            roles[defaultRole] = new AppRole(Guid.NewGuid(), defaultRole, defaultRole, AppRoleKinds.ROLE, null, true);
        }

        _appRoles[clientId] = roles;
    }

    public Task<Result<IReadOnlyList<AppRole>, Error>> GetAppRolesAsync(string clientId, CancellationToken cancellationToken) =>
        Task.FromResult(_appRoles.TryGetValue(clientId, out ConcurrentDictionary<string, AppRole>? roles)
            ? Result.Success<IReadOnlyList<AppRole>, Error>([.. roles.Values.OrderBy(role => role.Name, StringComparer.Ordinal)])
            : IdentityProviderErrors.AppNotFound());

    public Task<UnitResult<Error>> CreateAppRoleAsync(string clientId, AppRole role, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(role);
        if (!_appRoles.TryGetValue(clientId, out ConcurrentDictionary<string, AppRole>? roles))
        {
            return Task.FromResult(UnitResult.Failure(IdentityProviderErrors.AppNotFound()));
        }

        return Task.FromResult(roles.TryAdd(role.Name, role with { Id = Guid.NewGuid() })
            ? UnitResult.Success<Error>()
            : UnitResult.Failure(IdentityProviderErrors.RoleExists(role.Name)));
    }

    public Task<UnitResult<Error>> UpdateAppRoleAsync(string clientId, AppRole role, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(role);
        ConcurrentDictionary<string, AppRole> roles = _appRoles[clientId];
        if (RoleVersionBumpFails && roles.TryGetValue(role.Name, out AppRole? current) && current.Version != role.Version)
        {
            return Task.FromResult(UnitResult.Failure(IdentityProviderErrors.Unavailable()));
        }

        roles[role.Name] = role with { Id = roles.TryGetValue(role.Name, out AppRole? old) ? old.Id : Guid.NewGuid() };
        return Task.FromResult(UnitResult.Success<Error>());
    }

    public IReadOnlySet<string> CompositesOf(string clientId, string role) =>
        _composites.TryGetValue($"{clientId}/{role}", out HashSet<string>? names) ? names : new HashSet<string>(StringComparer.Ordinal);

    public Task<Result<IReadOnlyList<string>, Error>> GetRoleCompositesAsync(string clientId, string roleName, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success<IReadOnlyList<string>, Error>([.. CompositesOf(clientId, roleName).Order(StringComparer.Ordinal)]));

    public Task<UnitResult<Error>> SetRoleCompositesAsync(
        string clientId,
        string roleName,
        IReadOnlyCollection<string> add,
        IReadOnlyCollection<string> remove,
        CancellationToken cancellationToken)
    {
        HashSet<string> names = _composites.GetOrAdd($"{clientId}/{roleName}", _ => new HashSet<string>(StringComparer.Ordinal));
        names.UnionWith(add);
        names.ExceptWith(remove);
        return Task.FromResult(UnitResult.Success<Error>());
    }

    public Task<UnitResult<Error>> DeleteAppRoleAsync(string clientId, string name, CancellationToken cancellationToken) =>
        Task.FromResult(_appRoles[clientId].TryRemove(name, out _)
            ? UnitResult.Success<Error>()
            : UnitResult.Failure(IdentityProviderErrors.RoleNotFound(name)));

    public Task<UnitResult<Error>> SetClientRolesAsync(
        Guid userId,
        string clientId,
        IReadOnlyCollection<string> grant,
        IReadOnlyCollection<string> revoke,
        CancellationToken cancellationToken)
    {
        if (!_accounts.TryGetValue(userId, out Account? account))
        {
            return Task.FromResult(UnitResult.Failure(IdentityProviderErrors.UserNotFound()));
        }

        RoleChanges.Add((userId, [.. grant], [.. revoke]));
        bool access = Apps.Contains(clientId) || grant.Contains(AppRoles.ACCESS_DENIED) || revoke.Contains(AppRoles.ACCESS_DENIED);
        _accounts[userId] = access
            ? account with { DeniedApps = grant.Count > 0 ? [.. account.DeniedApps.Append(clientId)] : [.. account.DeniedApps.Where(app => app != clientId)] }
            : account.WithRolesIn(clientId, [.. account.RolesIn(clientId).Except(revoke).Union(grant)]);
        return Task.FromResult(UnitResult.Success<Error>());
    }

    public Task<Result<IReadOnlyList<AppAccessInfo>, Error>> GetAppAccessAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(_accounts.TryGetValue(userId, out Account? account)
            ? Result.Success<IReadOnlyList<AppAccessInfo>, Error>(
                [.. Apps.Append(MANAGER_1C).Order(StringComparer.Ordinal).Select(app => new AppAccessInfo(app, $"Приложение {app}", !account.DeniedApps.Contains(app)))])
            : IdentityProviderErrors.UserNotFound());

    public Task<Result<LoginEventsSettings, Error>> GetLoginEventsSettingsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(EventsUnavailable
            ? Result.Failure<LoginEventsSettings, Error>(IdentityProviderErrors.Unavailable())
            : Result.Success<LoginEventsSettings, Error>(LoginEventsSettings));

    public Task<Result<IReadOnlyList<AdminEvent>, Error>> GetAdminEventsAsync(
        IReadOnlyCollection<string> resourceTypes,
        IReadOnlyCollection<string> operationTypes,
        int first,
        int max,
        CancellationToken cancellationToken) =>
        Task.FromResult(EventsUnavailable
            ? Result.Failure<IReadOnlyList<AdminEvent>, Error>(IdentityProviderErrors.Unavailable())
            : Result.Success<IReadOnlyList<AdminEvent>, Error>(
            [
                .. AdminEvents
                    .Where(found => resourceTypes.Contains(found.ResourceType) && operationTypes.Contains(found.OperationType))
                    .Skip(first)
                    .Take(max),
            ]));

    public Task<Result<IReadOnlyList<LoginEvent>, Error>> GetLoginEventsAsync(
        Guid? userId,
        IReadOnlyCollection<string> types,
        int first,
        int max,
        CancellationToken cancellationToken) =>
        Task.FromResult(EventsUnavailable ? Result.Failure<IReadOnlyList<LoginEvent>, Error>(IdentityProviderErrors.Unavailable()) : Result.Success<IReadOnlyList<LoginEvent>, Error>(
        [
            .. LoginEvents
                .Where(found => (userId is null || found.UserId == userId) && types.Contains(found.Type))
                .Skip(first)
                .Take(max),
        ]));

    public void AddSession(TestUser user, string sessionId, params string[] apps)
    {
        ArgumentNullException.ThrowIfNull(user);
        _sessions[sessionId] = (user.Id, apps);
    }

    public Task<Result<IReadOnlyList<string>, Error>> GetLinkedProvidersAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(_accounts.ContainsKey(userId)
            ? Result.Success<IReadOnlyList<string>, Error>(_linked.TryGetValue(userId, out string[]? providers) ? providers : [])
            : IdentityProviderErrors.UserNotFound());

    public Task<UnitResult<Error>> UnlinkProviderAsync(Guid userId, string provider, CancellationToken cancellationToken)
    {
        if (!_linked.TryGetValue(userId, out string[]? providers) || !providers.Contains(provider, StringComparer.Ordinal))
        {
            return Task.FromResult(UnitResult.Failure(IdentityProviderErrors.UserNotFound()));
        }

        _linked[userId] = [.. providers.Where(found => !string.Equals(found, provider, StringComparison.Ordinal))];
        Unlinked.Add((userId, provider));
        return Task.FromResult(UnitResult.Success<Error>());
    }

    public Task<Result<IReadOnlyList<IdentitySession>, Error>> GetSessionsAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success<IReadOnlyList<IdentitySession>, Error>(
        [
            .. _sessions
                .Where(session => session.Value.UserId == userId)
                .OrderBy(session => session.Key, StringComparer.Ordinal)
                .Select(session => new IdentitySession(session.Key, "10.0.0.1", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, session.Value.Apps)),
        ]));

    public Task<UnitResult<Error>> DeleteSessionAsync(string sessionId, CancellationToken cancellationToken)
    {
        DeletedSessions.Add(sessionId);
        _sessions.TryRemove(sessionId, out _);
        return Task.FromResult(UnitResult.Success<Error>());
    }

    /// <summary>Каких пользователей сервис удалил (удаление аккаунта, 15.3).</summary>
    public Collection<Guid> DeletedUsers { get; } = [];

    /// <summary>Удаление пользователя «падает» (Keycloak недоступен).</summary>
    public bool DeleteUnavailable { get; set; }

    /// <summary>Сколько «длится» удаление пользователя (тесту нужно, чтобы две реплики пересеклись).</summary>
    public TimeSpan DeleteDelay { get; set; }

    /// <summary>Какой пароль задан человеку при создании (тесту первичной настройки: проверить, что задан и не попал куда не надо).</summary>
    public Dictionary<Guid, string> Passwords { get; } = [];

    /// <summary>Атрибуты, с которыми создан человек (<see cref="CreateUserAsync"/>).</summary>
    public Dictionary<Guid, IReadOnlyDictionary<string, string>> CreatedAttributes { get; } = [];

    /// <summary>Пароли с этим значением сервер входа отклоняет политикой проекта (утёкший, простой).</summary>
    public HashSet<string> RejectedPasswords { get; } = [];

    /// <summary>Создание человека и установка пароля падают, как при недоступном сервере входа.</summary>
    public bool CreateUnavailable { get; set; }

    /// <summary>Установка пароля бросает исключение (сбой или отмена запроса посреди создания).</summary>
    public bool SetPasswordThrows { get; set; }

    public Task<Result<Guid, Error>> CreateUserAsync(NewUser user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (CreateUnavailable)
        {
            return Task.FromResult(Result.Failure<Guid, Error>(IdentityProviderErrors.Unavailable()));
        }

        if (_accounts.Values.Any(account =>
            string.Equals(account.User.Username, user.Username, StringComparison.OrdinalIgnoreCase)
            || (user.Email is not null && string.Equals(account.User.Email, user.Email, StringComparison.OrdinalIgnoreCase))))
        {
            return Task.FromResult(Result.Failure<Guid, Error>(IdentityProviderErrors.UserExists()));
        }

        Guid id = Guid.CreateVersion7();
        user.Attributes.TryGetValue("phone", out string? phone);
        user.Attributes.TryGetValue("active_mode", out string? mode);
        _accounts[id] = new Account(
            new IdentityUser(id, user.Username, user.Email, phone, mode, true, DateTimeOffset.UtcNow, EmailVerified: user.EmailVerified,
                OwnerProtected: (user.Attributes.TryGetValue(UserAttributes.OWNER, out string? owner) && owner == UserAttributes.OWNER_PROTECTED)
                    || (user.Attributes.TryGetValue(UserAttributes.MAIN_ADMIN, out string? main) && main == "true")),
            [],
            false,
            []);
        CreatedAttributes[id] = user.Attributes;
        return Task.FromResult(Result.Success<Guid, Error>(id));
    }

    public Task<UnitResult<Error>> SetPasswordAsync(Guid userId, string password, CancellationToken cancellationToken)
    {
        if (SetPasswordThrows)
        {
            throw new InvalidOperationException("Установка пароля прервана.");
        }

        if (CreateUnavailable)
        {
            return Task.FromResult(UnitResult.Failure(IdentityProviderErrors.Unavailable()));
        }

        if (!_accounts.TryGetValue(userId, out Account? account))
        {
            return Task.FromResult(UnitResult.Failure(IdentityProviderErrors.UserNotFound()));
        }

        if (RejectedPasswords.Contains(password))
        {
            return Task.FromResult(UnitResult.Failure(IdentityProviderErrors.PasswordRejected()));
        }

        Passwords[userId] = password;
        _accounts[userId] = account with { HasPassword = true };
        return Task.FromResult(UnitResult.Success<Error>());
    }

    public async Task<UnitResult<Error>> DeleteUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (DeleteUnavailable)
        {
            return UnitResult.Failure(IdentityProviderErrors.Unavailable());
        }

        if (DeleteDelay > TimeSpan.Zero)
        {
            await Task.Delay(DeleteDelay, cancellationToken);
        }

        if (!_accounts.TryRemove(userId, out _))
        {
            return UnitResult.Failure(IdentityProviderErrors.UserNotFound());
        }

        DeletedUsers.Add(userId);
        return UnitResult.Success<Error>();
    }

    public Task<UnitResult<Error>> LogoutUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (LogoutFailure is not null)
        {
            return Task.FromResult(UnitResult.Failure(LogoutFailure));
        }

        foreach (string sessionId in _sessions.Where(session => session.Value.UserId == userId).Select(session => session.Key).ToList())
        {
            _sessions.TryRemove(sessionId, out _);
        }

        Logouts.Add(userId);
        return Task.FromResult(UnitResult.Success<Error>());
    }

    /// <param name="ClientRoles">Роли в sandbox-api.</param>
    /// <param name="OtherApps">Роли в других приложениях: clientId → роли.</param>
    private sealed record Account(
        IdentityUser User,
        IReadOnlyList<string> ClientRoles,
        bool HasPassword,
        IReadOnlyList<string> DeniedApps,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? OtherApps = null)
    {
        public IReadOnlyList<string> RolesIn(string clientId) =>
            string.Equals(clientId, SERVICE_APP, StringComparison.Ordinal) ? ClientRoles : OtherApps?.GetValueOrDefault(clientId) ?? [];

        public Account WithRolesIn(string clientId, IReadOnlyList<string> roles) =>
            string.Equals(clientId, SERVICE_APP, StringComparison.Ordinal)
                ? this with { ClientRoles = roles }
                : this with { OtherApps = new Dictionary<string, IReadOnlyList<string>>(OtherApps ?? new Dictionary<string, IReadOnlyList<string>>(), StringComparer.Ordinal) { [clientId] = roles } };
    }
}
