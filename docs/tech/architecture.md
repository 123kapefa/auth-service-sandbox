# Архитектура

Как устроен сервис входа и почему части лежат там, где лежат. Решения с причинами — в [ADR](adr/README.md); здесь —
карта и сквозные механизмы. Как этим пользоваться — в [основной документации](../README.md).

## Из чего состоит

```
браузер ──► страницы входа (Keycloak + тема login-theme)
   │                     │
   │            Keycloak (realm = проект) ◄── плагин code-login (Java)
   │                     ▲   ▲
   ▼                     │   │ Admin API (служебная учётка, минимальные права)
сервис входа (.NET, BFF) ┘   │
 админка /admin, кабинет /account, API  ──► Redis (отметки отзыва и версий доступа)
   │                                    ──► Postgres сервиса (журнал, очередь событий, подписки, приглашения)
   ▼
сервисы проекта (пакеты Platform.*): проверяют токен сами, ходят друг к другу по ключам
```

| Часть | Где | Зачем |
|---|---|---|
| Keycloak 26.4 и его БД | `compose.yaml`, `infra/keycloak/` | пользователи, пароли, сессии, токены, 2FA, ключи доступа; realm — один проект |
| Realm как код | `infra/keycloak/realm/sandbox-realm.json`, шаблон нового проекта | воспроизводимые настройки; импорт только в пустую БД, старым стендам — мигратор |
| Плагин Keycloak (Java) | `infra/keycloak/providers/code-login` | вход по коду, форма входа с нормализацией номера, BCrypt, доступ к приложению, маппер ролей, оформление, внешние провайдеры (Яндекс ID, Госуслуги), лимиты и бюджет кодов, способы входа, смена номера, второй фактор для админов, письма о новом устройстве, проверка паролей по утечкам, привязка внешнего входа кодом, `step_up`/`mfa_at` в токене |
| Тема входа и писем | `login-theme/` (Keycloakify, React + FreeMarker) | страницы входа и письма в стиле проекта; собирается в jar внутри образа Keycloak |
| Сервис входа | `src/AuthService.*` (.NET) | BFF (вход, cookie, refresh, выход), режимы, API админки и кабинета, ключи сервисов, журнал, очередь событий и вебхуки, приглашения |
| Админка и кабинет | `frontend/` (React, FSD) | свой интерфейс вместо консоли Keycloak; попадает в образ сервиса |
| Общие библиотеки | `src/Shared/Authentication*`, `src/Shared/Events`, пакеты `Platform.*` | проверка токена, политики, права, отзыв, токен сервиса по ключу, единый формат ошибок, приём событий (`Platform.AuthService.Events`) — подключает каждый сервис проекта |
| TypeScript-клиент | `packages/auth-service-client` | вход, обновление и выход по публичному API, React-обвязка, адаптер NextAuth; не публикуется, в CI не собирается |
| Описание API | `docs/api/openapi.json`, `src/AuthService.Api/Configuration/OpenApiConfiguration.cs` | OpenAPI 3.0 публичных `/auth`, `/me`, `/security`: хранится в репозитории, вшито в сборку, отдаётся по `/openapi/v1.json`, расхождение с кодом ловит CI |
| Мигратор настроек | `scripts/project/migrate-realms.py`, образ `realm-migrator` | нумерованные миграции realm, версия — атрибут realm |
| Перенос пользователей | `src/AuthService.LegacyImport` | разовый перенос с BCrypt-хэшами; после переезда не нужен |
| Заглушка внешних провайдеров | `infra/idp-stub/` | вход через Яндекс ID, Госуслуги, телефонию и капчу на стенде без ключей |
| Развёртывание | `deploy/`, `deploy/helm/platform-auth`, `.github/workflows/` | Compose, Helm, CI, релиз по тегу |

Правило границы: **пароли, секреты 2FA и ключи доступа видит только Keycloak.** Сервис входа их не получает — кабинет
просит у Keycloak действие (`kc_action`) и показывает итог ([ADR 0008](adr/0008-own-ui-sensitive-in-keycloak.md)).

## Модель: проект, приложение, роль

- Проект = realm Keycloak. Люди и страницы входа свои, проекты друг друга не видят
  ([ADR 0002](adr/0002-project-realm-app-client.md)).
- Приложение = клиент Keycloak, носитель ролей и адресат токена (`aud`). Аккаунт один на проект, права в каждом
  приложении свои.
- Право = роль клиента с атрибутом `kind=permission` (`source=code` — объявлено кодом, `source=admin` — создано в
  админке). Роль = составная роль клиента `kind=role`, в составе права; `builtin=true` — не удалить.
- Роль = режим. У человека сколько угодно ролей, работает он в одной: атрибут `active_mode` (приложение сервиса) или
  `active_mode.{clientId}` (другие приложения). Режим больше недоступен — становится ролью по умолчанию.
- Права и роли — в Keycloak, объявляет их код приложения ([ADR 0003](adr/0003-permissions-in-keycloak.md)).

## Токен

Access-токен — 15 минут, подпись RS256, проверка по ключам realm без обращения к Keycloak.

| Claim | Что |
|---|---|
| `iss`, `aud` | realm; приложение-адресат (у ключа с правами — ещё и адресаты приложений) |
| `sub`, `sid` | пользователь; сессия |
| `role`, `available_roles` | роли приложения (без прав) |
| `active_mode`, `permissions` | активный режим и права этого режима |
| `access_version`, `mode_version` | версии доступа пользователя и роли режима (умный рефреш) |
| `phone`, `auth_time` | телефон; время входа (для «недавнего входа») |
| `app_permissions` | у токена сервиса по ключу: права в приложениях |
| `step_up`, `mfa_at` | подтверждение действий ([ADR 0031](adr/0031-step-up-per-app.md)): `step_up` — «право → уровень» (`recent`, `second-factor`) для прав активного режима с уровнем выше `none`; `mfa_at` — когда человек последний раз подтвердил второй фактор (секунды Unix, нет — фактора в сессии не было). У токена сервиса по ключу их нет |

Маппер `platform-app-roles` (плагин) кладёт `role`, `available_roles`, `permissions`, `step_up`, `mfa_at` и версии. Стандартный маппер
добавил бы и права, потому что роли составные. Свои client scopes realm отключают встроенные, поэтому `sub` даёт
scope `openid-min`.

## Вход в приложение (BFF)

1. `GET /auth/login?return_to=` — сервис кладёт state, PKCE-verifier и `return_to` в зашифрованную одноразовую cookie
   `auth_login` (10 минут) и отправляет на Keycloak (Code + PKCE S256).
2. `GET /auth/callback` — обмен кода на токены, cookie `accessToken` (Path `/`, живёт как токен) и `refreshToken`
   (Path `/auth/`), переход на проверенный `return_to`. По https (`Cookies:Secure=true`) имена с приставкой `__Host-`
   (`__Host-accessToken`, `__Host-refreshToken`, обе Path `/`): браузер не примет их с `Domain` и без `Secure`, подменить
   с соседнего поддомена нельзя ([ADR 0015](adr/0015-csrf-header-host-cookies.md)).
3. `POST /auth/refresh` — ротация: новый refresh, старый сразу недействителен. `POST /auth/logout` — сессия в
   Keycloak завершается, cookie удаляются всегда.

Cookie httpOnly, `SameSite=Lax`, `Secure` по окружению, **без `Domain`**: только для хоста сервиса входа. С родительским
доменом `refreshToken` (Path `/auth/`) и `accessToken` уходили бы на любой поддомен проекта, и любое приложение получило
бы сессию человека; поэтому `Cookies:Domain` убран, а заданный вручную — ошибка старта. SSO приложений — через сессию
Keycloak: каждое приложение входит само (PKCE) и носит токен в заголовке. `refresh` и `logout` только POST.
Защита от CSRF — не только `SameSite=Lax`: меняющий запрос (не GET/HEAD/OPTIONS/TRACE) с cookie токена и без `Authorization`
должен нести заголовок `X-Requested-With`, иначе 403 `auth.csrf_header_required`; проверка — middleware пакета
`Platform.Authentication`, оно подключается само, админка и кабинет ставят заголовок в клиенте API.
Сервисы проекта читают токен из заголовка; чтение cookie `accessToken` включается явной
настройкой (у сервиса входа). Тот же сценарий для страницы стороннего приложения — модуль `/sdk/platform-login.js`.

## Мгновенный отзыв и умный рефреш

Подпись и срок JWT проверяются локально, поэтому без дополнительной проверки отозванный токен жил бы до 15 минут
([ADR 0004](adr/0004-instant-revocation-redis.md)). Любое действие, снимающее доступ, ставит отметку в Redis; хук
`OnTokenValidated` из `Shared/Authentication` проверяет её у каждого запроса.

| Отметка | Когда | Что отклоняется |
|---|---|---|
| `auth:revoked:session:{sid}` | выход, завершение сессии, back-channel logout, блокировка, «выйти везде» | все токены сессии |
| `auth:revoked:user:{sub}` = T | блокировка, «выйти везде» | выданные раньше T (для токенов без sid) |
| `auth:revoked:app:{azp}:{sub}` = T | закрыт доступ к приложению | токены этого приложения |
| `auth:changed:user:{sub}` = версия | выданы или сняты роли | токены с меньшим `access_version` |
| `auth:changed:mode:{клиент}:{роль}` = версия | изменён состав роли | токены режима с меньшим `mode_version` |

Отметки живут 16 минут (дольше токена). Проверка идёт через Redis с коротким кэшем в памяти (2 с); экземпляр,
поставивший отметку, сбрасывает свой кэш сразу, остальные узнают за время кэша.

Отозванный токен (блокировка, сессия) получает обычный 401. Изменение доступа (роли, состав роли) — 401 с
`error_description="access_changed"`: клиент делает `POST /auth/refresh`, получает новый токен и `changes`
(что добавилось и убралось) и повторяет запрос без перелогина. **Версии, а не время**: `iat` в секундах, и токен той
же секунды прошёл бы проверку. Порядок записи — сначала Keycloak, потом Redis.

Back-channel logout: Keycloak сообщает сервису о сессиях, завершённых у него (кабинет, консоль); сервис проверяет
подпись `logout_token` и ставит отметку на сессию.

## Доступ к приложению

Встроенного «закрыть одно приложение» в Keycloak нет — завершается только сессия целиком. Поэтому: роль
`access-denied` у клиента приложения, исполнитель политики клиентов `platform-app-access` (не выдаёт и не обновляет
токены; ловит и вход по паролю, `RESOURCE_OWNER_PASSWORD_CREDENTIALS_RESPONSE`) и последний шаг сценария входа
`platform-app-access-check` со страницей «Доступ закрыт». Для приложения, у которого токены выдаёт другой клиент входа,
атрибут клиента `platform.app` указывает, у какого приложения смотреть `access-denied`.

## Админка: два уровня

Сервис вызывает Admin API Keycloak от служебной учётки клиента `*-bff` — браузеру Admin API недоступен. Права учётки
минимальные: `view-users`, `manage-users`, `view-events`, `query-clients`, точечные FGAP v2 (`view`, `map-roles`,
`map-roles-composite`, `manage`) только на клиенты приложений, `manage-branding`, `manage-sign-in`. `view-clients`
целиком не выдаётся: открывает секреты всех клиентов.

- **Админ проекта** — права режима `admin` в токене; действует на все приложения, видит всех людей.
- **Админ приложения** — права управления среди ролей *в самом приложении*; управляет только его ролями и доступом.
  В приложение сервиса входа так не войти: там действуют только права режима из токена, иначе админ в режиме
  покупателя обошёл бы режим.
- Менеджер работает только с покупателями; с собой нельзя блокировать, менять роль, закрывать доступ; выдать роль с
  управлением ролями — только после недавнего входа (5 минут, `auth_time`, `/auth/login?reauth=true`).
- Роль выдаётся и снимается только в пределах собственных прав (`UserRolesHandler.WithinOwnRightsAsync`): права
  меняемых ролей должны быть у самого меняющего; исключение — `roles.manage` (токен или роль в приложении). Права —
  из токена в приложении сервиса, из действующих ролей — в другом приложении. Тем же правилом (`OwnRights`) ограничены ключи
  сервисов (`ServiceKeysHandler.WithinOwnRightsAsync`): выдать, изменить или перевыпустить ключ можно в пределах своих прав,
  `service.users.read`/`service.access.check` сводятся к `users.view`, `service.catalog.declare` — к `roles.manage`.
- **Действия поддержки за человека** ([ADR 0030](adr/0030-support-actions.md), [support-actions.md](../support-actions.md)): `ChangePhoneHandler` (смена номера: проверки, `UpdateUserAsync` с логином, письмо через `IAccountNotices.PhoneChangedAsync` →
  ресурс плагина `platform-account-notice`, журнал и событие одной записью, `AccessRevoker.EndAllSessionsAsync`), `SignInMethodsHandler.UnlinkByAdminAsync` (отвязка по `UnlinkBlocker`, как в кабинете), карточка пользователя с `passkeys` и `recoveryCodes` из учётных данных
  Keycloak (`GetCredentialsAsync`). Права `users.phone.change` и `users.credentials.manage` — уровень аккаунта, только режим `admin`. Смена номера — только цели без ролей в приложении сервиса входа (`AdminTargets.FindAsync(onlyCustomers: true)`).
  Метрики — `AuthMetrics.SupportAction` и `SupportNotice`.
- Журнал действий — таблица `auth.audit_entries` («по возможности»: сбой базы не отменяет уже выполненное действие, запись и событие для подписчиков теряются — метрики `auth_audit_write_failed_total`, `auth_events_not_queued_total`). Входы — события
  Keycloak, хранятся 30 дней.

## Сервис — сервису: ключи

Ключ = confidential-клиент Keycloak `service-{код}` со служебной учёткой ([ADR 0005](adr/0005-service-keys.md)).
Токен — `client_credentials`; в нём только права ключа и `client_id`. Выдача — через client registration API
по разрешению техника (initial access token), поэтому у сервиса входа нет права управлять всеми клиентами; токен
управления своим клиентом хранится в базе, зашифрован DataProtection. Перевыпуск: срочный (старое перестаёт
действовать сразу) или плановый `keepTokens`; сервис перечитывает секрет из файла. Отзыв: сначала гасятся выданные
токены, потом удаляется клиент. Приложение объявляет свои права и роли при старте ключом (`PUT /auth/services/catalog`,
право `service.catalog.declare`).

## Коды и способы входа

([ADR 0009](adr/0009-sign-in-methods-chosen-by-person.md), [ADR 0010](adr/0010-codes-call-before-sms.md))

- Вход по коду — собственный аутентификатор плагина: код на телефон звонком-сбросом (4 цифры), SMS запасным путём,
  код на почту. Два шага: логин, затем способ; незнакомый логин неотличим от известного.
- Защита от накрутки: пауза, лимиты на номер, IP и диапазон, страны, капча, дневной бюджет проекта (исчерпание
  выключает только SMS), письма админам при 80 % и 100 %, метрики. Счётчики — в общем хранилище Keycloak
  (`SingleUseObjectProvider`), не атомарны.
- Человек выключает способы входа в кабинете (`disabled_sign_in_methods`); без ключа доступа или приложения-
  аутентификатора пароль и телефон не выключить, хотя бы один способ остаётся. Проект задаёт рамки (`platform.sign-in.*`),
  переходный период и обязательную 2FA. Настройки проекта — атрибуты realm (`platform.codes.*`, `platform.sign-in.*`),
  доступ к ним — ресурсы realm `platform-codes`, `platform-sign-in`.
- Внешний вход (Яндекс ID, Госуслуги/ЕСИА) — свои провайдеры в плагине; привязка к существующему аккаунту — шаг `platform-link-confirm`
  ([ADR 0032](adr/0032-link-external-login.md)): пароль (`LinkPasswordForm`), а у кого пароля нет — код на подтверждённую почту или номер аккаунта (`LinkCodeStep`, свои коды `CodeStore.LINK` и свои лимиты `CodeLimitStore.LINK`). `syncMode: IMPORT`: данные после первого входа не обновляются.
- Телефония и капча — за интерфейсами; на стенде — заглушка `idp-stub`.

## Усиление входа

Пять защит ([login-hardening.md](../login-hardening.md)); состояние хранит Keycloak, сервис входа даёт админке и кабинету путь к нему.

- **Второй фактор для ролей с правами управления** (`AdminSecondFactorRules`, действие `platform-admin-second-factor` в плагине). Включается атрибутом realm `platform.mfa.admin-required`; ресурс realm `platform-admin-mfa`, право роли Keycloak `manage-sign-in`
  у служебной учётки сервиса (`SecondFactorSettingsHandler`, `KeycloakAdminSecondFactor`). Список пяти прав задан дважды — `AdminSecondFactorRules.PRIVILEGED_PERMISSIONS` и `AdminSecondFactorRequirement.PrivilegedPermissions`; совпадение держит тест `AdminSecondFactorPermissionsTests`.
  Условный шаг «код из приложения» — штатный, он включается наличием приложения у человека; действие добавляет только настройку фактора и экраны «войдите ключом» и «войдите заново». Отметка в сессии единого входа — `platform.admin-second-factor.passed`.
- **Уведомление о входе с нового устройства** (`Features/NewDeviceNotices`). Вызывается из `/auth/callback` после записи устройства (`LoginDeviceRecorder`), в фоне (`NewDeviceNoticeDispatcher`, срок 30 с), решение — `NewDeviceNotifier`; письмо или SMS шлёт ресурс плагина `platform-account-notice`
  (событие `new-device`, `new-device-notices-off`, `linked`). Отпечаток — `NewDeviceFingerprint` («браузер · система»), счёт суток — по `login_devices.notice_sent_at`, настройка человека — атрибут пользователя `new_device_notices`.
- **Проверка паролей по утечкам** — политика паролей realm `platformPwned` (`PwnedPasswordPolicyProvider`, `PwnedPasswords`: k-анонимность, таймаут 2 с, пауза 60 с, кэш 10 минут); переключатель — ресурс `platform-pwned` (`PwnedSettingsResource`, сервис — `PwnedPasswordSettingsHandler`). Адрес — настройка SPI `api-url`.
- **Привязка внешнего входа кодом** — см. выше, ADR 0032. Миграция 0011 заменяет шаг во вложенном сценарии.
- **Step-up** ([ADR 0031](adr/0031-step-up-per-app.md)). Уровень права — два атрибута роли клиента: `stepUp` (из `AddAppCatalog`) и `stepUpAdmin` (админ через `PUT …/permissions/{name}/step-up`); итог — максимум (`StepUpRules.effective` в плагине, `AppRole.EffectiveStepUp` в сервисе).
  Маппер кладёт в токен `step_up` и `mfa_at` (`SecondFactorAt`: шаги `authenticators-completed` и заметка сессии `platform.second-factor.at`); пакет проверки токенов (`StepUp`, `StepUpRequirementHandler`, `PlatformAuthorizationResultHandler`) отвечает 401 `auth.step_up_required`.
  `GET /auth/login?level=…` — вход заново (`LoginHandler`) и проверка «фактор настроен».

## Оформление

Название, логотип, акцент и тема проекта и приложения хранятся в Keycloak (realm и клиенты); их читают страницы входа,
письма и кабинет. Менять их можно только через плагин `platform-branding` служебной учёткой с ролью `manage-branding`.
Ключ приложения в запросе входа (`/auth/login?app={clientId}`) выбирает оформление приложения поверх проекта.

## Перенос пользователей с BCrypt

([ADR 0007](adr/0007-bcrypt-migration.md)) Разовый `partialImport` с хэшем (`credentialData.algorithm = "bcrypt"`)
через временный клиент `legacy-import` (`manage-realm`; только импорт сохраняет Id). Плагин проверяет BCrypt
(`PasswordHashProvider`, BouncyCastle из Keycloak, первые 72 байта), при первом верном входе Keycloak
перехеширует пароль в argon2. Id сохраняются, чтобы ссылки других сервисов не ломались.

## События, очередь доставки и приглашения

([ADR 0024](adr/0024-events-and-subscriptions.md), [ADR 0026](adr/0026-staff-invitations.md); как пользоваться — [events.md](../events.md))

- **Очередь (outbox)** — таблица `auth.outbox_messages`. Событие пишется в той же транзакции, что и запись журнала действий (`IAuditLog.RecordAsync(…, events)`); блокировка по ключу
  сохраняет порядок номеров, равный порядку фиксации. Фоновый `OutboxDispatcher` берёт сообщения одним запросом `FOR UPDATE SKIP LOCKED` с арендой (`Outbox:LeaseSeconds`): реплики не берут одно сообщение дважды,
  упавшая отдаёт его по истечении аренды. Владение подтверждается номером попытки: отметки опоздавшего экземпляра не применяются. Более раннее недоставленное сообщение с тем же ключом не пускает следующее;
  паузы растут вдвое от 5 с до часа, после `Outbox:MaxAttempts` сообщение «мёртвое» (порядок его не ждёт, хранится `Outbox:DeadRetentionDays`). Остановка сервиса возвращает непрочитанное без траты попытки.
- **Получатели очереди** — `IOutboxHandler`; сейчас один — `WebhookOutboxHandler`: подпись `HMAC-SHA256` ключом подписки, заголовки `X-Auth-*`, `WebhookSender` с защитой от SSRF (IP проверяется в момент соединения,
  редиректов нет). Очередь общая, получателей можно добавить.
- **Подписки** — `auth.event_subscriptions`; раскладка по подпискам при записи события: сообщение на каждую подходящую подписку, ключ порядка — «подписка:человек».
- **События Keycloak** (создан, удалён, смена почты) подбирает `KeycloakEventsPoller` опросом журнала событий и admin-events; позиция опроса и отпечатки взятых событий — в таблицах
  `external_event_cursors` и `processed_external_events`; потолок страниц и перекрытие — настройки `Events:*`.
- **Приглашения** — таблица `auth.invitations` (токен — только SHA-256), принятие в `/auth/callback` после обычного входа (`InvitationAcceptance`), роли выдаёт `UserRolesHandler`;
  запись журнала и событие `invitation.accepted` — одной транзакцией (подписчикам тип не рассылается).

## Персональные данные

([ADR 0027](adr/0027-consent-as-login-action.md), [ADR 0028](adr/0028-data-subject-rights.md), [ADR 0029](adr/0029-retention-and-logs-without-personal-data.md); как пользоваться — [personal-data.md](../personal-data.md))

- **Согласие** — обязательное действие Keycloak `platform-consent` (плагин `code-login`, `ConsentAction`): настройки проекта в атрибутах realm `platform.consent.*`, согласие человека в его атрибутах; админка ходит в ресурс плагина
  `/realms/{realm}/platform-consent/settings` (`KeycloakConsent`, `ConsentSettingsHandler`), доступ — роль realm `manage-sign-in` служебной учётки. Таблицы согласий в базе сервиса нет.
- **Выгрузка** — `DataExportHandler` собирает файл из Keycloak (профиль, способы входа, сессии, события входа) и базы сервиса (устройства, журнал); состав — `DataExportContents`.
- **Удаление аккаунта** — `AccountDeletionHandler` (запрос, отмена) и фоновый `AccountDeletionWorker` → `AccountDeletionProcessor` (проверка «последний админ» в `LastAdminCheck`, точка невозврата, удаление в Keycloak, отзыв токенов,
  стирание данных сервиса, событие `user.deleted`). Запросы — `auth.account_deletion_requests`; взятие — `FOR UPDATE SKIP LOCKED` с арендой, номер взятия подтверждает владение, общая блокировка (advisory lock) на «удаление админов».
- **Сроки хранения** — `RetentionWorker` → `RetentionCleaner` (пачками, по видам), таблица политики — `RetentionPolicyHandler`, состояние запусков в памяти — `RetentionState`.
- **Журнал Keycloak без логина и IP** — слушатель `platform-event-log` (`EventLogListener`), маскирование — `PersonalData` в плагине.

## Единый формат ошибок

([ADR 0025](adr/0025-unified-error-format.md), список кодов — [api-errors.md](../api-errors.md))

`ApiError` в пакете `Platform.Authentication` пишет тот же конверт, что и сценарии (`Envelope`), для всего, что отвечает конвейер: 401/403 с причиной, 404, 405, 413, 415, 400 разбора, 429, 500 и 503. Подключается стартовым фильтром пакета
сам, поэтому любой сервис проекта получает формат без вызовов. Ответ, у которого уже есть тело, не трогается.

## Инфраструктура

CI на каждый PR (сборка с анализаторами, тесты, админка, тема, плагин, уязвимые пакеты, gitleaks, модель EF против
миграций); живые проверки стенда, Kubernetes и копий — ночью, на тег и на PR по метке `run-heavy` (один раз, когда ветка готова); релиз тегом `vX.Y.Z` — образы в GHCR, пакеты в GitHub
Packages, версия одна на всё (`scripts/package/check-version.sh`). Секреты — Infisical ([ADR 0011](adr/0011-secrets-infisical.md)),
миграции — EF вперёд и нумерованные миграции realm ([ADR 0012](adr/0012-realm-migrations.md)), Kubernetes — Helm
([ADR 0013](adr/0013-release-ghcr-helm.md)). Порядок развёртывания: мигратор базы → раскатка → мигратор realm.
