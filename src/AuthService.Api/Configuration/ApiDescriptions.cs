using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;
using PlatformAuth;

namespace AuthService.Api.Configuration;

/// <summary>
/// Тексты описания API (по-русски): заголовок, теги, схемы защиты, единый формат ошибки <c>ApiError</c> и подписи операций.
/// Порядок путей, методов и схем в файле зафиксирован (сортировкой): иначе описание, собранное на другой ОС, отличалось бы порядком.
/// </summary>
internal static class ApiDescriptions
{
    private const string API_ERROR = "ApiError";
    private const string BEARER = "bearer";
    private const string COOKIE = "cookie";

    // Теги в порядке показа; путь попадает в первый подходящий (правила ниже).
    private static readonly (string Name, string Description)[] _tags =
    [
        ("Вход и сессия", "Вход через Keycloak, обновление и завершение сессии, смена режима (роли), переходы в личный кабинет."),
        ("Профиль и безопасность", "Данные текущего пользователя, оформление, устройства и сессии, журнал входов."),
        ("Способы входа пользователя", "Какими способами входит сам пользователь: пароль, код, ключи доступа, внешние аккаунты."),
        ("Удаление аккаунта", "Человек сам просит удалить свой аккаунт: запрос после недавнего входа, 14 дней ожидания (настройка), отмена в любой момент до срока; единственный админ приложения сначала передаёт права."),
        ("Первичная настройка", "Создание первого админа проекта по одноразовому коду из журнала сервиса, пока админа нет (ADR 0035); без входа, лимит по IP."),
        ("Приглашения", "Приглашения пользователей в приложение: создание и повтор администратором, переход по ссылке без входа."),
        ("Подписки на события", "Подписки сервисов на события пользователей и доступа (вебхуки с подписью): список, создание, смена ключа подписи."),
        ("Ключи сервисов", "Ключи доступа сервисов проекта к API сервиса входа: выпуск, перевыпуск, права, отзыв."),
        ("API для сервисов", "Вызовы сервисов проекта по своему ключу: каталог приложения, поиск пользователей, проверка доступа."),
        ("Пользователи", "Администрирование пользователей: список, карточка, роль, блокировка, сессии, доступ к приложениям."),
        ("Роли и права", "Роли и права приложений и их назначение пользователям."),
        ("Способы входа проекта", "Настройки способов входа проекта и входа по коду."),
        ("Оформление", "Оформление страниц входа проекта и приложений."),
        ("Журнал", "Журнал действий администраторов и событий входа."),
    ];

    private static readonly (Func<string, bool> Match, string Tag)[] _rules =
    [
        (path => path.StartsWith("/auth/admin/subscriptions", StringComparison.Ordinal), "Подписки на события"),
        (path => path.StartsWith("/auth/admin/services", StringComparison.Ordinal), "Ключи сервисов"),
        (path => path.StartsWith("/auth/services/", StringComparison.Ordinal), "API для сервисов"),
        (path => path.StartsWith("/auth/first-setup", StringComparison.Ordinal), "Первичная настройка"),
        (path => path.StartsWith("/auth/projects", StringComparison.Ordinal), "Проекты установки"),
        (path => path.StartsWith("/auth/invite/", StringComparison.Ordinal) || path.Contains("/invitations", StringComparison.Ordinal), "Приглашения"),
        (path => path.StartsWith("/me/sign-in-methods", StringComparison.Ordinal), "Способы входа пользователя"),
        (path => path.StartsWith("/me/account-deletion", StringComparison.Ordinal), "Удаление аккаунта"),
        (path => path.StartsWith("/me", StringComparison.Ordinal) || path.StartsWith("/security/", StringComparison.Ordinal), "Профиль и безопасность"),
        (path => path.StartsWith("/auth/admin/sign-in/", StringComparison.Ordinal) || path.StartsWith("/auth/admin/codes/", StringComparison.Ordinal), "Способы входа проекта"),
        (path => path.Contains("/branding", StringComparison.Ordinal), "Оформление"),
        (path => string.Equals(path, "/auth/admin/apps", StringComparison.Ordinal) || (path.StartsWith("/auth/admin/apps/{code}/", StringComparison.Ordinal) && path.EndsWith("/web", StringComparison.Ordinal)), "Приложения проекта"),
        (path => path.StartsWith("/auth/admin/external-login", StringComparison.Ordinal), "Внешний вход проекта"),
        (path => path.Contains("/audit", StringComparison.Ordinal) || path.StartsWith("/auth/admin/login-events", StringComparison.Ordinal) || path.StartsWith("/auth/admin/retention", StringComparison.Ordinal), "Журнал"),
        (path => path.Contains("/roles", StringComparison.Ordinal) || path.Contains("/permissions", StringComparison.Ordinal), "Роли и права"),
        (path => path.StartsWith("/auth/admin/", StringComparison.Ordinal), "Пользователи"),
        (path => path.StartsWith("/auth/", StringComparison.Ordinal), "Вход и сессия"),
    ];

    // Подписи операций. Ключ — «МЕТОД путь».
    private static readonly Dictionary<string, string> _summaries = new(StringComparer.Ordinal)
    {
        ["GET /auth/login"] = "Начать вход: перенаправление на страницу входа Keycloak",
        ["GET /auth/callback"] = "Завершить вход: обмен кода на токены, установка cookie и переход в приложение",
        ["POST /auth/refresh"] = "Обновить токены по refresh-токену",
        ["POST /auth/logout"] = "Выйти: завершить сессию и очистить cookie",
        ["POST /auth/backchannel-logout"] = "Выход по инициативе Keycloak (back-channel logout)",
        ["POST /auth/mode"] = "Сменить активный режим (роль)",
        ["GET /auth/modes"] = "Режимы (роли), доступные пользователю",
        ["GET /auth/account"] = "Перейти в личный кабинет",
        ["GET /auth/account/security"] = "Перейти в раздел безопасности кабинета",
        ["GET /auth/account/devices"] = "Перейти в раздел устройств кабинета",
        ["GET /auth/first-setup"] = "Первичная настройка открыта? 200 — да, 404 — закрыта (причина не раскрывается)",
        ["POST /auth/first-setup"] = "Создать первого админа проекта по одноразовому коду из журнала сервиса (только пока админа нет)",
        ["GET /auth/invite/{token}"] = "Открыть приглашение по ссылке",
        ["GET /me"] = "Текущий пользователь",
        ["GET /me/profile"] = "Профиль текущего пользователя",
        ["GET /me/branding"] = "Оформление страниц для текущего пользователя",
        ["GET /me/security"] = "Сведения о безопасности аккаунта",
        ["GET /me/data-export"] = "Выгрузить свои данные (файл JSON; не чаще 5 раз в час; без секретов)",
        ["GET /me/sign-in-methods"] = "Способы входа пользователя",
        ["PUT /me/sign-in-methods/{method}"] = "Включить или выключить способ входа",
        ["DELETE /me/sign-in-methods/providers/{provider}"] = "Отвязать внешний аккаунт",
        ["GET /me/notifications"] = "Настройки уведомлений",
        ["PUT /me/notifications"] = "Включить или выключить уведомление о входе с нового устройства",
        ["GET /me/account-deletion"] = "Состояние удаления аккаунта",
        ["POST /me/account-deletion"] = "Запросить удаление аккаунта",
        ["DELETE /me/account-deletion"] = "Отменить удаление аккаунта",
        ["GET /security/logins"] = "История входов",
        ["GET /security/sessions"] = "Мои сессии",
        ["POST /security/sessions/{sessionId}/terminate"] = "Завершить сессию",
        ["POST /security/sessions/terminate-all-others"] = "Завершить все сессии, кроме текущей",
        ["GET /auth/services/users/{userId}"] = "Пользователь по идентификатору",
        ["GET /auth/services/users"] = "Поиск пользователей",
        ["GET /auth/services/users/{userId}/access"] = "Проверить доступ пользователя к приложению",
        ["POST /auth/services/colleague-accounts"] = "Завести рабочий аккаунт приглашаемого коллеги (только вход сотрудников, ключ проекта с правом service.colleagues.invite)",
        ["PUT /auth/services/catalog"] = "Объявить каталог прав и ролей приложения",
        ["GET /auth/projects"] = "Проекты установки (только вход сотрудников; в обычном проекте — 404)",
        ["GET /auth/admin/me"] = "Административные права текущего пользователя",
        ["GET /auth/admin/users"] = "Список пользователей",
        ["GET /auth/admin/users/{userId}"] = "Карточка пользователя",
        ["GET /auth/admin/apps/{clientId}/users"] = "Пользователи приложения",
        ["GET /auth/admin/users/{userId}/apps"] = "Доступ пользователя к приложениям",
        ["PUT /auth/admin/users/{userId}/apps/{clientId}/access"] = "Дать или отозвать доступ пользователя к приложению",
        ["PUT /auth/admin/users/{userId}/role"] = "Назначить роль пользователя",
        ["PUT /auth/admin/users/{userId}/restriction"] = "Заблокировать или разблокировать пользователя",
        ["GET /auth/admin/users/{userId}/sessions"] = "Сессии пользователя",
        ["POST /auth/admin/users/{userId}/logout"] = "Завершить все сессии пользователя",
        ["POST /auth/admin/users/{userId}/password-reset"] = "Сбросить пароль пользователя",
        ["DELETE /auth/admin/users/{userId}/two-factor"] = "Отключить второй фактор пользователя",
        ["GET /auth/admin/users/{userId}/sign-in-methods"] = "Способы входа пользователя (для администратора)",
        ["POST /auth/admin/users/{userId}/sign-in-methods/reset"] = "Сбросить способы входа пользователя",
        ["PUT /auth/admin/users/{userId}/phone"] = "Сменить номер телефона пользователя",
        ["DELETE /auth/admin/users/{userId}/external-logins/{provider}"] = "Отвязать внешний вход пользователя",
        ["GET /auth/admin/apps/{clientId}/roles"] = "Роли приложения",
        ["POST /auth/admin/apps/{clientId}/roles"] = "Создать роль приложения",
        ["PUT /auth/admin/apps/{clientId}/roles/{name}"] = "Изменить роль приложения",
        ["DELETE /auth/admin/apps/{clientId}/roles/{name}"] = "Удалить роль приложения",
        ["GET /auth/admin/apps/{clientId}/permissions"] = "Права приложения",
        ["POST /auth/admin/apps/{clientId}/permissions"] = "Создать право приложения",
        ["DELETE /auth/admin/apps/{clientId}/permissions/{name}"] = "Удалить право приложения",
        ["PUT /auth/admin/apps/{clientId}/permissions/{name}/step-up"] = "Подтверждение действия по праву (step-up): none, recent или second-factor; ниже объявленного приложением нельзя",
        ["GET /auth/admin/apps/{clientId}/users/{userId}/roles"] = "Роли пользователя в приложении",
        ["PUT /auth/admin/apps/{clientId}/users/{userId}/roles"] = "Назначить роли пользователя в приложении",
        ["GET /auth/admin/apps/{clientId}/invitations"] = "Приглашения приложения",
        ["POST /auth/admin/apps/{clientId}/invitations"] = "Создать приглашение",
        ["GET /auth/admin/apps/{clientId}/invitations/roles"] = "Роли, которые можно выдать приглашением",
        ["POST /auth/admin/apps/{clientId}/invitations/{id}/resend"] = "Отправить приглашение повторно",
        ["POST /auth/admin/apps/{clientId}/invitations/{id}/revoke"] = "Отозвать приглашение",
        ["GET /auth/admin/subscriptions"] = "Список подписок",
        ["GET /auth/admin/subscriptions/event-types"] = "Типы событий, на которые можно подписаться",
        ["POST /auth/admin/subscriptions"] = "Создать подписку (ключ подписи показывается один раз)",
        ["PUT /auth/admin/subscriptions/{id}"] = "Изменить подписку",
        ["POST /auth/admin/subscriptions/{id}/rotate-secret"] = "Выпустить новый ключ подписи подписки",
        ["DELETE /auth/admin/subscriptions/{id}"] = "Удалить подписку",
        ["GET /auth/admin/services"] = "Ключи сервисов проекта",
        ["GET /auth/admin/services/grantable"] = "Права, которые можно выдать ключу сервиса",
        ["POST /auth/admin/services"] = "Выпустить ключ сервиса (секрет показывается один раз)",
        ["POST /auth/admin/services/{code}/rotate"] = "Перевыпустить ключ сервиса",
        ["PUT /auth/admin/services/{code}/permissions"] = "Изменить права ключа сервиса",
        ["DELETE /auth/admin/services/{code}"] = "Отозвать ключ сервиса",
        ["GET /auth/admin/sign-in/methods"] = "Способы входа проекта",
        ["PUT /auth/admin/sign-in/methods"] = "Изменить способы входа проекта",
        ["GET /auth/admin/sign-in/methods/{method}/affected"] = "Кого затронет отключение способа входа",
        ["GET /auth/admin/codes/settings"] = "Настройки входа по коду",
        ["PUT /auth/admin/codes/settings"] = "Изменить настройки входа по коду",
        ["GET /auth/admin/codes/usage"] = "Расход кодов входа",
        ["GET /auth/admin/consent-settings"] = "Настройки согласия на обработку персональных данных",
        ["PUT /auth/admin/consent-settings"] = "Изменить настройки согласия на обработку персональных данных (смена версии — согласие заново)",
        ["GET /auth/admin/second-factor-settings"] = "Требование второго фактора для ролей с правами управления",
        ["PUT /auth/admin/second-factor-settings"] = "Включить или выключить требование второго фактора для ролей с правами управления (при следующем входе)",
        ["GET /auth/admin/pwned-password-settings"] = "Проверка паролей по базам утечек: включена ли",
        ["PUT /auth/admin/pwned-password-settings"] = "Включить или выключить проверку паролей по базам утечек (наружу уходит только короткая часть хеша)",
        ["GET /auth/admin/phone-settings"] = "Поле номера: страна по умолчанию, страны проекта (по странам кодов) и таблица стран",
        ["PUT /auth/admin/phone-settings"] = "Выбрать страну по умолчанию для поля номера на страницах входа",
        ["GET /auth/admin/apps"] = "Приложения проекта: код, название, адреса возврата, роль по умолчанию",
        ["POST /auth/admin/apps"] = "Создать приложение проекта (клиент с ролями, область токена и клиент входа; нужен свежий вход)",
        ["PUT /auth/admin/apps/{code}/web"] = "Заменить адреса возврата приложения: от одного до пяти (нужен свежий вход)",
        ["GET /auth/admin/external-login"] = "Внешний вход проекта: провайдеры (Яндекс ID), включён ли, Client ID, задан ли секрет (последние 4 знака), адрес возврата для кабинета провайдера. Секрета в ответе нет",
        ["PUT /auth/admin/external-login/esia"] = "Настроить Госуслуги (ЕСИА): мнемоника, адрес и токен сервиса подписи (токен только на запись), хэш сертификата, среда; создаётся выключенным, включить можно после проверки подключения или явным обходом (нужен свежий вход)",
        ["POST /auth/admin/external-login/esia/check"] = "Проверить подключение Госуслуг по сохранённым значениям: сервис подписи отвечает, подпись корректна (ГОСТ), сертификат действует, хэш совпал; в ответе — шаги и результат (нужен свежий вход)",
        ["PUT /auth/admin/external-login/{alias}"] = "Настроить внешний вход: Client ID, секрет (только на запись), включить и выключить; пустое поле — не менять (нужен свежий вход)",
        ["GET /auth/admin/branding"] = "Оформление проекта",
        ["PUT /auth/admin/branding"] = "Изменить оформление проекта",
        ["GET /auth/admin/apps/{clientId}/branding"] = "Оформление приложения",
        ["PUT /auth/admin/apps/{clientId}/branding"] = "Изменить оформление приложения",
        ["GET /auth/admin/audit"] = "Журнал действий администраторов",
        ["GET /auth/admin/apps/{clientId}/audit"] = "Журнал действий по приложению",
        ["GET /auth/admin/login-events"] = "События входа",
        ["GET /auth/admin/retention"] = "Хранение данных: сроки по видам данных и результат очистки (только чтение)",
    };

    private static readonly Dictionary<string, string> _statusTexts = new(StringComparer.Ordinal)
    {
        ["200"] = "Успех: данные в result.",
        ["400"] = "Запрос не разобран или данные не прошли проверку.",
        ["401"] = "Нужен вход: токен не передан или не принят.",
        ["403"] = "Недостаточно прав (причина — в коде ошибки).",
        ["404"] = "Объект или адрес не найден.",
        ["409"] = "Конфликт с текущим состоянием.",
        ["429"] = "Слишком много запросов: повторите через время из заголовка Retry-After.",
        ["500"] = "Внутренняя ошибка сервера: назовите поддержке traceId.",
    };

    private static bool IsRedirect(string route) =>
        route is "/auth/login" or "/auth/callback" || route.StartsWith("/auth/account", StringComparison.Ordinal) || route.StartsWith("/auth/invite/", StringComparison.Ordinal);

    public static void DescribeDocument(OpenApiDocument document)
    {
        document.Info = new OpenApiInfo
        {
            Title = "Сервис входа — публичный API",
            Version = "1.0",
            Description = "Вход, сессии, профиль, администрирование доступа и API для сервисов проекта. Все ответы — единый конверт " +
                "{ result, error, isError, timeGenerated, traceId }; при ошибке result равен null, а error описан схемой ApiError " +
                "(машинный код в error.messages[].code, полный перечень — docs/api-errors.md). Человек передаёт access-токен в cookie " +
                "или заголовке Authorization; сервисы проекта вызывают /auth/services/* по токену своего ключа.",
        };
        document.Servers = [];
        document.Tags = new HashSet<OpenApiTag>(_tags.Select(tag => new OpenApiTag { Name = tag.Name, Description = tag.Description }));

        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>(StringComparer.Ordinal)
        {
            [BEARER] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                Description = "Access-токен в заголовке Authorization: Bearer. Для сервисов проекта — токен, полученный по ключу сервиса.",
            },
            [COOKIE] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Cookie,
                Name = AuthCookies.ACCESS_TOKEN,
                Description = "Access-токен в cookie (имя по https — с приставкой __Host-). Запрос, меняющий данные, с cookie " +
                    "должен нести заголовок X-Requested-With (защита от CSRF).",
            },
        };

        // Единый формат ошибки (14.4): тот же конверт, что у успешных ответов, но result всегда null.
        document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal);
        document.Components.Schemas[API_ERROR] = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Description = "Единый ответ с ошибкой: любой отказ сервиса (сценария, аутентификации, прав, лимита, маршрута, сбой) приходит в этом виде. " +
                "Код для программы — error.messages[].code; error.behavior = Transient означает, что повтор запроса может помочь.",
            Required = new HashSet<string>(["result", "error", "isError", "timeGenerated"], StringComparer.Ordinal),
            Properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
            {
                ["result"] = new OpenApiSchema { Description = "Всегда null при ошибке.", Type = JsonSchemaType.Null },
                ["error"] = new OpenApiSchemaReference("Error", document),
                ["isError"] = new OpenApiSchema { Type = JsonSchemaType.Boolean, Description = "Всегда true." },
                ["timeGenerated"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "date-time", Description = "Когда сформирован ответ (UTC)." },
                ["traceId"] = new OpenApiSchema
                {
                    Type = JsonSchemaType.String | JsonSchemaType.Null,
                    Description = "Идентификатор трассы запроса (тот же в заголовке X-Trace-Id): по нему поддержка находит записи сервиса и Keycloak.",
                },
            },
        };

        // Порядок в файле не зависит от порядка регистрации и ОС.
        OpenApiPaths sorted = [];
        foreach ((string path, IOpenApiPathItem item) in document.Paths.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (item is OpenApiPathItem { Operations: { } operations } pathItem)
            {
                pathItem.Operations = operations.OrderBy(entry => entry.Key.Method, StringComparer.Ordinal).ToDictionary(entry => entry.Key, entry => entry.Value);
            }

            sorted[path] = item;
        }

        document.Paths = sorted;
        document.Components.Schemas = document.Components.Schemas.OrderBy(entry => entry.Key, StringComparer.Ordinal).ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
    }

    public static void DescribeOperation(
        OpenApiOperation operation, OpenApiDocument? document, string method, string path, IReadOnlyList<IAuthorizeData> authorize)
    {
        // Ограничения параметров маршрута ({userId:guid}) в описание не попадают.
        string route = Regex.Replace(path.Length > 1 ? path.TrimEnd('/') : path, @"\{(?<name>\w+):[^}]*\}", "{${name}}", RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1));
        string key = method.ToUpperInvariant() + " " + route;
        operation.Summary = _summaries.TryGetValue(key, out string? summary) ? summary : throw new InvalidOperationException($"Нет подписи в описании API для «{key}»: добавьте её в ApiDescriptions.");
        operation.OperationId = null;

        string tag = Array.Find(_rules, rule => rule.Match(route)).Tag;
        operation.Tags = new HashSet<OpenApiTagReference>([new OpenApiTagReference(tag, document)]);

        // Ответы с ошибкой — единый ApiError, а не конверт успеха.
        if (operation.Responses is not null)
        {
            if (IsRedirect(route))
            {
                // Эти адреса отвечают переходом, а не данными.
                operation.Responses = new OpenApiResponses
                {
                    ["302"] = new OpenApiResponse { Description = "Перенаправление (адрес в заголовке Location)." },
                };
            }

            foreach ((string code, IOpenApiResponse response) in operation.Responses)
            {
                if (response is OpenApiResponse { Description: { } description } plain && _statusTexts.TryGetValue(code, out string? russian)
                    && (description.Length == 0 || description.All(char.IsAscii)))
                {
                    plain.Description = russian;
                }
            }

            if (string.Equals(route, "/me/data-export", StringComparison.Ordinal))
            {
                // Файл, а не конверт: состав — DataExportContents (раздел about внутри файла).
                operation.Description = "Файл JSON со всеми данными текущего человека: профиль, способы входа, устройства, сессии, журнал входов, согласие, роли и доступ к приложениям, записи журнала аудита. " +
                    "Без секретов (пароль, коды, ключи доступа, токены) и без данных других людей — что входит и что нет, перечислено в разделе about файла. " +
                    "Ответ — вложение (Content-Disposition: attachment; filename=my-data-ГГГГ-ММ-ДД.json) с Cache-Control: no-store; недавний вход не нужен, " +
                    "частота — не чаще 5 раз в час на человека (429 с Retry-After); каждая выгрузка записывается в журнал аудита без содержимого.";
                if (operation.Responses.TryGetValue("200", out IOpenApiResponse? file) && file is OpenApiResponse ok)
                {
                    ok.Description = "Файл JSON (вложение), не конверт: поля описаны схемой.";
                }
            }

            foreach ((string code, IOpenApiResponse response) in operation.Responses)
            {
                if (int.TryParse(code, out int status) && status >= 400 && response is OpenApiResponse { Content: { } content })
                {
                    foreach (OpenApiMediaType media in content.Values)
                    {
                        media.Schema = new OpenApiSchemaReference(API_ERROR, document);
                    }
                }
            }
        }

        if (authorize.Count > 0)
        {
            bool serviceOnly = authorize.Any(item => string.Equals(item.Policy, AuthPolicies.SERVICE, StringComparison.Ordinal));
            operation.Security = serviceOnly
                ? [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(BEARER, document)] = [] }]
                :
                [
                    new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(BEARER, document)] = [] },
                    new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(COOKIE, document)] = [] },
                ];
        }
    }
}
