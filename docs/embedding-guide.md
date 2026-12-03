# Как встроить сервис входа в свой проект

Пошагово: от пустой машины до сервисов проекта, которые пускают людей по их правам и друг друга — по ключам.
Всё ниже проверено на примере магазина (`samples/shop`: «Заказы» и «Уведомления», проверка — `scripts/keycloak/check-shop.sh`);
устройство и причины решений — в [технической документации](tech/architecture.md), что мешало при встраивании — в [ловушках](tech/pitfalls.md#встраивание-чужого-проекта).

## Что получится

```
                   ┌────────── сервер входа (Keycloak) ──────────┐
 человек ──вход──▶ │ проект = realm: люди, приложения, их роли   │ ◀── ключ сервиса (client_id + секрет)
                   └───────▲───────────────────────────▲────────┘
                           │ админка, кабинет, API     │ токены
                   сервис входа проекта       сервисы проекта («Заказы», «Уведомления»)
```

- **Проект** — свои люди, свои страницы входа (тема, название, логотип), свои приложения. Один сервер входа держит
  сколько угодно проектов.
- **Приложение** — то, во что входят люди и у чего есть права (`orders.view`) и роли (`customer`, `manager`). Роль =
  режим: у сотрудника-покупателя две роли, работает он в одной из них.
- **Сервис входа проекта** — админка (`/admin`), личный кабинет (`/account`) и API для сервисов проекта.
- **Ключ** — у каждого сервиса проекта свой. По нему сервис берёт токен и ходит к другим сервисам — только туда, куда
  админ выдал ему права. Чужой сервис без ключа не пройдёт.

## 1. Поставить сервис входа

Нужны образы `platform-auth-service`, `platform-auth-keycloak` и `platform-auth-realm-migrator` и Docker Compose 2.20+.
Образы каждого релиза лежат в GHCR: `ghcr.io/123kapefa/platform-auth-service:<версия>` (в `auth/.env` —
`AUTH_REGISTRY=ghcr.io/123kapefa/` и `AUTH_VERSION`, перед первым запуском — `docker login ghcr.io` с токеном GitHub,
право `read:packages`). Другой источник — реестр компании или локальная сборка `scripts/package/build-images.sh`.

```yaml
# compose.yaml проекта
include:
  - path: auth/compose.yaml          # копия deploy/compose.yaml
    env_file: auth/.env              # по образцу deploy/.env.example
```

В `auth/.env` — несекретное: внешний адрес сервера входа (`AUTH_KEYCLOAK_URL`), код проекта (`AUTH_REALM`), версия и
реестр. Секреты (пароли баз, секрет входа, сертификат для ключей DataProtection) — в хранилище Infisical, окружение
`prod`, и подставляются при запуске: `infisical run --env=prod -- docker compose up -d --wait` ([secrets.md](secrets.md)).
Без обязательных переменных compose не стартует и пишет, чего не хватает. Снаружи — только через прокси с https: порты
публикуются на `127.0.0.1`. Прокси к Keycloak пропускает только `/realms/<код проекта>` и `/resources`; `/realms/master` и
`/admin` (мастер-админка) снаружи закрыты — иначе пароль мастер-админа можно перебирать из интернета, к ним ходят по
SSH-туннелю или с самой машины. Готовые конфиги nginx и Caddy и проверка своего прокси —
[environments.md](environments.md#прокси-к-keycloak-что-пускать-наружу).

**Kubernetes** — вместо compose Helm-чарт `deploy/helm/platform-auth` из репозитория на теге версии: по две реплики
сервиса и Keycloak, миграторы — хуки Helm, секреты — оператор Infisical. Что нужно до установки, установка, создание
проекта в кластере и новая версия — [release.md](release.md#развернуть-в-kubernetes), устройство чарта —
[kubernetes.md](kubernetes.md). Шаги 3–8 ниже те же.

## 2. Создать проект

```bash
scripts/project/create-project.sh shop "Магазин" https://auth.shop.example.com   # realm и секрет входа (в AUTH_BFF_CLIENT_SECRET)
scripts/project/add-admin.py shop 79990000001 --email admin@shop.example.com      # первый админ
REALM=shop scripts/keycloak/registration-token.sh                                  # разрешение выдавать ключи → AUTH_REGISTRATION_TOKEN
```

Почта для кодов и сброса пароля — `SMTP_HOST`, `SMTP_PORT`, `SMTP_FROM`, `SMTP_USER`, `SMTP_PASSWORD` при создании
проекта. Локально без https — `DEV=1` (почта в Mailpit). Скрипты можно запускать повторно.

Оформление страниц входа (название, логотип, цвета) админ проекта настраивает в админке, раздел «Оформление».

## 3. Подключить приложение

```bash
# Приложение, куда входят люди: роль по умолчанию — у всех; --web — страница приложения (вход с неё)
scripts/project/add-app.py shop orders "Заказы" --default-role customer --web https://shop.example.com
# Внутренний сервис без людей — только права, которые выдают ключам других сервисов
scripts/project/add-app.py shop notifications "Уведомления"
```

Права и роли руками не заводят — их объявляет код приложения (шаг 4).

## 4. Сервис приложения

**Пакеты** — из GitHub Packages (`https://nuget.pkg.github.com/123kapefa/index.json`, каждый релиз; читать — с токеном
GitHub, право `read:packages`), фида компании или локального (`scripts/package/pack.sh` → `artifacts/nuget`).
Подключение — `deploy/nuget.config.example`:

```xml
<PackageReference Include="Platform.Authentication" />         <!-- проверка токенов, права, токен по ключу -->
<PackageReference Include="Platform.Authentication.Redis" />   <!-- мгновенный отзыв -->
<PackageReference Include="Platform.AuthService.Client" />     <!-- API сервиса входа, права из кода -->
<PackageReference Include="Platform.AuthService.Events" />     <!-- приём событий сервиса входа (шаг 9), если сервису они нужны -->
```

**Настройки** — адрес realm один раз; внутренний адрес — если сервис видит сервер входа не по внешнему (в Docker):

```json
"Authentication": {
  "Authority": "https://id.shop.example.com/realms/shop",
  "InternalAuthority": "http://auth-keycloak:8180/realms/shop",
  "Audience": "orders"
},
"ConnectionStrings": { "Redis": "auth-redis:6379" },   // с ACL — "auth-redis:6379,user=project-readonly,password=…"
"AuthService": { "BaseUrl": "http://auth-service:8080/" },
"ServiceToken": { "ClientId": "service-orders" }
```

Секрет ключа — файлом: `ServiceToken__ClientSecretFile=/run/secrets/orders-key` (секрет Docker/Kubernetes), или
переменной `ServiceToken__ClientSecret`. Из файла сервис берёт секрет при каждом новом токене — перевыпуск ключа без
перезапуска (шаг 8). Токен берётся только из заголовка `Authorization`; cookie сервиса входа читает только он сам. Если сервису всё же нужна cookie (он на одном хосте с сервисом входа), в `Authentication:AccessTokenCookie` — `__Host-accessToken` (имя без приставки не принимать: оно подменяется с поддомена), а его интерфейс шлёт на меняющих запросах заголовок `X-Requested-With`: пакет сам отвечает 403 `auth.csrf_header_required` на запрос с cookie без него. Не включайте в сервисах проекта CORS с `AllowAnyHeader` и `AllowCredentials`: на нём держится защита. На хосте сервиса входа по https refresh-cookie (`__Host-refreshToken`) уходит на все пути хоста — недоверенных сервисов на нём быть не должно, а прокси не пишет заголовок `Cookie` в журналы.

**`Program.cs`**:

```csharp
builder.Services.AddPlatformJwtAuthentication(builder.Configuration);   // подпись, издатель, адресат
builder.Services.AddPlatformAuthorization();
builder.Services.AddPlatformPermissions();                              // права — из токена
builder.Services.AddPlatformTokenRevocation(builder.Configuration);     // блокировка, «выйти везде», смена ролей — сразу

// Права и роли — из кода: при старте сервис отправляет их в сервис входа своим ключом
builder.Services.AddAppCatalog(builder.Configuration, catalog => catalog
    .Permission("orders.view", "Свои заказы")
    .Permission("orders.manage", "Все заказы")
    .Role("customer", "Покупатель", "orders.view")
    .Role("manager", "Сотрудник", "orders.view", "orders.manage"));

app.MapGet("/api/orders", ...).RequirePermissions("orders.view");     // человек с правом
app.MapGet("/api/me", ...).RequireUser();                             // любой вошедший человек
app.MapPost("/api/notifications", ...).RequireService("notifications.send");   // только сервис по ключу с правом
```

Право, которое проверяет код, в админке не удалить; роли заводятся один раз — дальше их составом управляет админ.

### Подтверждение опасных действий (step-up)

Вход общий на проект, но отдельное право можно защитить подтверждением: перед отменой заказа человек должен был войти не раньше нескольких минут назад (`recent`) или ещё и подтвердить второй фактор (`second-factor`).
Приложение объявляет **минимум** в каталоге, админ проекта может только усилить (в админке, раздел «Роли» приложения, карточка «Права», у права блок «Подтверждение», [access-and-roles.md](access-and-roles.md)); итог — максимум.

```csharp
using AuthService.Contracts.Services;   // StepUpLevels

builder.Services.AddAppCatalog(builder.Configuration, catalog => catalog
    .Permission("orders.cancel", "Отменить свой заказ", StepUpLevels.RECENT)   // или .RequireStepUp("orders.cancel", StepUpLevels.RECENT)
    .Role("customer", "Покупатель", "orders.view", "orders.cancel"));

app.MapPost("/api/orders/{number:int}/cancel", ...).RequirePermissions("orders.cancel");
```

Больше ничего в сервисе не нужно: `RequirePermissions` сам смотрит claim `step_up` токена и отвечает **401 `auth.step_up_required`**, когда вход не свежий (`error.details`: `level` и `maxAgeSeconds`; заголовок `WWW-Authenticate` по RFC 9470).
Срок «свежего» входа — `StepUp:RecentMinutes` в настройках **вашего** сервиса (по умолчанию 5, от 1 до 1440). Пример — `orders.cancel` в «Заказах» (`samples/shop`, проверка `check-step-up.sh`).

**Обработка 401 на странице.** Это не истёкший токен: обновлять его не нужно. Нужно отправить человека на повторный вход и вернуть обратно, а после возврата повторить действие (несохранённый ввод сохраняет приложение):

- модуль `platform-login.js`: `PlatformLogin.create({ …, onStepUpRequired: (needed) => показать «Подтвердите вход» })`, по кнопке — `auth.confirmStepUp()` (повторный вход `prompt=login`); `auth.stepUpOf(тело ответа)` — разобрать ответ своих запросов; `auth.fetch` такой 401 не обновляет и не повторяет;
- TypeScript-клиент: ошибка `AuthServiceError` с `error.stepUp`, опция `onStepUpRequired` у `createAuthClient`, `loginUrl({ returnTo, reauth: true, level })`; в React — `useStepUp()` (`required`, `confirm()`, `dismiss()`).

**Ограничения.** Приложение на **старом** пакете `Platform.Authentication` claim `step_up` игнорирует: защиты нет, пока пакет не обновлён; токены, выданные до усиления, действуют до обновления (около 15 минут), а объявление из кода токены не переиздаёт.
`GET /auth/login?reauth=true&level=second-factor` у человека без второго фактора отвечает 409 `auth.second_factor_not_configured`, но приложения на своём OIDC-клиенте (`platform-login.js`, NextAuth) этой проверки не получают: человек без фактора увидит тот же 401 после возврата,
и приложение само должно сказать, что фактор настраивается в кабинете. Человек только с ключом доступа может войти паролем и снова получить 401. Действия самого сервиса входа (выдача `admin`, смена номера, удаление аккаунта) используют прежнее
`auth.reauthentication_required`. Все детали — [login-hardening.md](login-hardening.md#подтверждение-действия-приложения-step-up), решение — [ADR 0031](tech/adr/0031-step-up-per-app.md).

## 5. Страница приложения

Готовый модуль входа — у сервиса входа проекта, своей библиотеки не нужно:

```html
<script src="https://auth.shop.example.com/sdk/platform-login.js"></script>
<script>
  const auth = PlatformLogin.create({
    authority: "https://id.shop.example.com/realms/shop",
    clientId: "orders-web",   // из add-app.py --web
    app: "orders",            // оформление приложения на страницах входа
  });
  await auth.handleRedirect();                   // вернулись со страницы входа
  if (!auth.isLoggedIn()) auth.login();          // или по кнопке
  const orders = await (await auth.fetch("/api/orders")).json();
</script>
```

`auth.fetch` сам обновляет токен, когда тот истёк или у человека изменились роли и режим (ответ `401 access_changed`).
Пример целиком — `samples/shop/Orders/wwwroot/index.html`. 401 `auth.step_up_required` (опасное действие требует подтвердить вход) модуль отдаёт как есть и сообщает `onStepUpRequired` — [подтверждение опасных действий](#подтверждение-опасных-действий-step-up).

## 6. Ключи: сервис сервису

1. Админка проекта → «Сервисы» → «Добавить сервис»: код `orders` (клиент `service-orders`), права в сервисе
   входа. Секрет показывается один раз — сразу в хранилище секретов.
   - `service.catalog.declare` — объявлять права и роли своего приложения (шаг 4), нужен каждому приложению с `AddAppCatalog`;
   - `service.users.read` — читать пользователя (телефон, почта, заблокирован ли);
   - `service.access.check` — есть ли у пользователя право (фоновые задачи без его токена).
2. Права в других приложениях — там же, «Права» → «В приложении «Уведомления»». Ключ «Заказов» с правом
   `notifications.send` получает токен, адресованный и «Уведомлениям»; в токене права разложены по приложениям, и
   каждый сервис видит только свои. Без такого права «Уведомления» токен ключа не примут (401).
3. В вызывающем сервисе:

```csharp
builder.Services.AddPlatformServiceToken(builder.Configuration);
builder.Services.AddHttpClient<NotificationsClient>(c => c.BaseAddress = new Uri("http://notifications:8080/"))
    .AddServiceToken();   // токен в каждый запрос; 401 — новый токен и повтор
```

То же — API: `PUT /auth/admin/services/orders/permissions` с
`{"permissions": ["service.catalog.declare", "notifications:notifications.send"]}`; что можно выдать —
`GET /auth/admin/services/grantable`.

## 7. Режимы

Человек с несколькими ролями в приложении выбирает режим сам: личный кабинет → «Профиль» → «Режим в приложениях».
Открытая страница приложения подхватит новый режим без повторного входа. Новому пользователю ничего выбирать не нужно:
пока режим не выбран, действует роль по умолчанию. API — `GET /auth/modes`, `POST /auth/mode { "app": "orders", "activeMode": "manager" }`.

## 8. Эксплуатация

- **Перевыпуск ключа.** Плановый — отметить «Плановая смена» (`{"keepTokens": true}`): выданные токены доживают свой
  срок (минуты), новый секрет кладут в файл — сервис подхватит его сам. Ключ мог утечь — без отметки: старый секрет и
  его токены перестают действовать сразу; сервис снова заработает, как только новый секрет окажется в файле.
- **Отзыв ключа** — сразу: новых токенов нет, выданные не принимаются.
- **Блокировка, «выйти везде», смена ролей** — сервисы видят сразу (через Redis сервиса входа, задержка до 2 секунд).
- **Новая версия** — поменять `AUTH_VERSION` и `docker compose up -d` (в Kubernetes — `helm upgrade` с чартом нового
  тега, [release.md](release.md#новая-версия)), перед этим — резервные копии обеих баз.
  Мигратор базы сервиса и мигратор настроек проектов отрабатывают сами до старта сервиса: проекты, созданные на
  старой версии, получают всё новое без ручных скриптов. Порядок, откат и обновление Keycloak —
  [migrations.md](migrations.md).
- **Лимиты запросов.** Сервис отвечает `429` с `Retry-After` (секунды) на частые `/auth/login`, `/auth/refresh` с одного IP и на `/auth/services/*` по ключу сервиса (по умолчанию 30 входов и 120 обновлений в минуту с адреса, 600 запросов в минуту на ключ; выгрузка данных человека — 5 в час, запрос и отмена удаления аккаунта — 5 в минуту на человека). Сервису-потребителю при 429 — подождать `Retry-After` и повторить, а не сразу. Если за вашим прокси все клиенты выглядят одним адресом, пропишите прокси в `ForwardedHeaders:TrustedNetworks`, иначе лимит общий на всех ([environments.md](environments.md#лимиты-на-запросы-к-сервису)).
- **Обращения в поддержку.** В каждом ответе сервиса — заголовок `X-Trace-Id`, в теле ошибки — `traceId`: по нему находятся записи сервиса и Keycloak в журналах и трассах ([monitoring.md](monitoring.md#логи-и-сквозная-трассировка)). Просите его у человека.
- **Метрики, оповещения, копии.** Prometheus собирает `auth-service:9100` и `auth-keycloak:9000`, дашборд и правила оповещений лежат в `deploy/monitoring`; копии обеих баз — сервис `auth-backup` (`docker compose --profile backup up -d`) или CronJob чарта. Что смотреть и что делать по каждому оповещению, сколько держит сервис — [operations.md](operations.md).
- **Версия пакетов** — одна на пакеты, образы и чарт; список версий — страница релизов GitHub, выпуск — [release.md](release.md). Локальный фид получает уникальную версию каждой сборки
  (`0.1.0-dev.…`) и файл `platform-version.props` с ней — проект на локальном фиде импортирует его
  (`samples/shop/Directory.Packages.props`), иначе кэш NuGet подсунет старый пакет. `RELEASE=1 pack.sh` — версия без суффикса.

## 9. События, клиент для браузера, описание API

Нужны не каждому проекту: подключайте, когда понадобится.

**События о людях** (заблокирован, сменились роли, закрыт доступ, создан, удалён). Сервис проекта подписывается, и сервис входа присылает их вебхуком с подписью — не нужно опрашивать API.
Подписку создаёт админ проекта (админка → «Подписки», ключ подписи виден один раз), приём в сервисе .NET — пакет `Platform.AuthService.Events` (`AddAuthServiceEvents`, `MapAuthServiceEvents`),
пример — «Уведомления» в `samples/shop`. Типы, формат, подпись, повторы, порядок, ротация ключа и что теряется при выключенной подписке — [events.md](events.md). Настройки вебхуков сервиса входа
(`Events:*`, в бою — только https и публичные адреса) — [environments.md](environments.md#события-очередь-доставки-и-приглашения). Доставка «хотя бы раз»: обработчик должен быть безопасен к повтору.

**TypeScript-клиент** — `packages/auth-service-client` (`@platform/auth-service-client`): вход, обновление и выход по публичному API сервиса (`/auth/login`, `/auth/refresh`, `/auth/logout`, `/me/`),
разбор ошибок в `AuthServiceError`, ожидание `Retry-After` при 429, одно обновление токена на все параллельные запросы при 401 (но не при `auth.step_up_required`: подтверждение входа — `onStepUpRequired`, `useStepUp()`). Без зависимостей; React нужен только для обвязки. Три входа:

| Что | Для чего |
|---|---|
| `createAuthClient` (`@platform/auth-service-client`) | свой фронтенд (SPA) на API сервиса входа |
| `@platform/auth-service-client/react` — `AuthProvider`, `useAuth`, `useStepUp` | состояние входа в React: `status`, `user`, `can`, `login`, `logout`; `useStepUp()` — подтверждение опасного действия |
| `@platform/auth-service-client/next-auth` — `authServiceProvider`, `authServiceCallbacks` | приложение на Next.js: вход — обычный OIDC (код + PKCE) с realm проекта, access-токен обновляется по refresh |

Что учесть:

- **Тот же сайт или общий прокси.** Сервис входа не отдаёт CORS-заголовков чужим источникам (а заголовок `X-Requested-With`, который клиент ставит на каждый запрос, вызывает preflight): из браузера клиент
  работает, когда страница приложения и сервис входа — на одном сайте или за общим прокси. Разные домены — через прокси приложения или вход по OIDC (NextAuth, `platform-login.js`, шаг 5).
- **С сервера приложения клиент с чужими cookie не вызывают:** refresh-cookie ротируется, а ответ с новым `Set-Cookie` принять некому. Серверный код проверяет токен пакетом `Platform.Authentication`.
- **Адаптер NextAuth:** у приложения должен быть клиент Keycloak (`add-app.py --web`); если токен обновить нельзя, в сессии `error === "RefreshTokenError"` — отправьте человека на вход. Выход из Keycloak
  адаптер не делает: `signOut` завершает сессию в приложении, но не обращается к Keycloak: следующий вход может пройти без пароля, пока жива сессия Keycloak. Сам адаптер проверен модульными тестами; в живом приложении
  (education-platform, Auth.js v5) вход проверен настроенным вручную провайдером `oidc` того же вида, а не этим пакетом. NextAuth v4 адаптер по форме поддерживает, но не проверялся.
- Пакет ставится из репозитория (`npm run build` в `packages/auth-service-client`); в реестр npm его не публикуют, в CI сейчас не собирают.

Подробности и примеры кода — [README пакета](../packages/auth-service-client/README.md).

**Описание API (OpenAPI).** Публичный API сервиса (`/auth/*`, `/me/*`, `/security/*`; без служебных `/health`, `/metrics`, демо и интерфейсов) описан в формате OpenAPI 3.0:

- сервис отдаёт его по `GET /openapi/v1.json` без входа и без лимита;
- тот же файл лежит в репозитории — `docs/api/openapi.json`: по нему можно сгенерировать клиента на своём языке, не поднимая сервис;
- файл **закоммичен и вшит в сборку**, сервис отдаёт его как есть; из кода его собирает тест, а CI (`scripts/ci/check-openapi.sh`) сравнивает собранное с закоммиченным и падает при расхождении;
- после правки эндпоинтов, контрактов или текстов описания (`src/AuthService.Api/Configuration/ApiDescriptions.cs`) — `scripts/api/update-openapi.sh` и коммит файла;
- настройка `OpenApi:ServeGenerated` (по умолчанию выключена) отдаёт ещё и собранное «на лету» описание — для тестов и обновления файла, в бою не нужна.

Секретов в описании нет: только формы запросов и ответов.

**Ошибки.** Любой ответ с ошибкой — один JSON: `error.messages[].code`, `type`, `behavior`, `traceId`. Это же верно для 401, 403, 404, 405, 415, 400, 429 и 500, в том числе у ваших сервисов, подключивших
`Platform.Authentication`. Коды и что с ними делать — [api-errors.md](api-errors.md).

**Привязка внешнего входа.** Если человек входит через Яндекс ID или Госуслуги и в проекте уже есть его аккаунт, страница входа просит подтвердить, что аккаунт его: паролем, а у кого пароля нет — кодом на подтверждённую почту или номер аккаунта.
Приложению ничего делать не нужно: это страницы сервиса входа. Для вашей поддержки: «код не пришёл» чаще всего значит, что у аккаунта нет подтверждённой почты и номера (человек входит другим способом и привязывает вход в кабинете) или сработала блокировка после серии неверных кодов — [login-hardening.md](login-hardening.md#привязка-внешнего-входа-кодом).

**Приглашение сотрудников.** Новому сотруднику роль выдаётся приглашением: админ получает ссылку и передаёт её (письмо сервис не шлёт), человек входит сам — [access-and-roles.md](access-and-roles.md#приглашения-сотрудников).

### Согласие и удаление аккаунта в вашем приложении

Что хранит сервис входа о людях, сколько и как выполняет запросы людей — [personal-data.md](personal-data.md). Приложению нужно знать три вещи.

**Если проект включил согласие**, после входа человек видит экран согласия. «Не согласен» прерывает вход:

- вход через сервис входа (`/auth/login`): `/auth/callback` отвечает ошибкой `auth.login.denied` (401); покажите человеку, что без согласия войти нельзя, и дайте повторить вход;
- вход напрямую по OIDC (NextAuth, `platform-login.js`): в адресе возврата `error=access_denied` — обрабатывайте как «вход отменён», а не как сбой, и не зацикливайте автоматический повторный вход (человек снова увидит тот же
  экран). Смена версии документа заставляет согласиться заново при следующем входе, уже открытые сессии не прерываются.

Токен согласие не несёт; приложения о согласии не спрашивают, это дело входа. Direct grant и token exchange согласия не спрашивают.

**Событие `user.deleted`.** Человек может сам удалить аккаунт в кабинете (через 14 дней после запроса, с возможностью отмены). Подпишитесь на `user.deleted` ([events.md](events.md#события)) и **удалите или обезличьте данные этого
человека у себя** (профиль, заказы, документы — по вашим правилам хранения): сервис входа отвечает только за свои данные. `data.source` — `self_service` (человек сам) или `keycloak` (удалили в консоли); `userId` — тот же `sub`, что был в токенах.
Телефона и почты в событии нет: если нужно найти данные по ним, сохраните соответствие `sub` у себя заранее. Событие приходит один раз, но доставка «хотя бы раз» — обработчик должен быть безопасен к повтору. Токены удалённого человека
перестают приниматься сразу.

**Выгрузка.** Человек скачивает файл в кабинете сервиса входа; в нём только то, что знает сервис входа (профиль, способы входа, устройства, сессии, история входов, согласие, роли, журнал о нём), и **нет данных внутри ваших
приложений**. Состав файла — [personal-data.md](personal-data.md#выгрузка-данных-человека) и раздел `about` в самом файле. Если вам нужна выгрузка своих данных, сделайте её в приложении.

## Если вход в проекте уже свой

Порядок тот же, плюс перенос пользователей: пароли BCrypt принимаются как есть
([migrating-users.md](migrating-users.md)), при первом входе пароль перехешируется. Сервисы меняют
проверку своего токена на `AddPlatformJwtAuthentication`, роли и права переезжают в каталог приложения из кода.
Перенос пользователей реального проекта ещё не проверяли ([планы](tech/roadmap.md#что-не-проверено)); переход проверки токенов
и входа проверен на тестовой копии education-platform (ниже).

### Пример: education-platform

LMS с собственным сервером входа (OpenIddict + ASP.NET Core Identity), двенадцать сервисов, фронтенд на Next.js. Подключены и проверены
на настоящих сервисах одиннадцать (все, кроме `telegram-bot-service`: ему нужен приватный submodule), вход фронтенда на страницы входа
проекта — в настоящем Chrome до кабинета и выхода, события сервиса входа — в `progress-service`.

| Слой | Было | Стало |
|---|---|---|
| Вход в браузере | NextAuth → `/connect/authorize` своего сервера | NextAuth → `/protocol/openid-connect/auth` (realm проекта, клиент `education-web`, PKCE) |
| Проверка токенов | `OpenIddict.Validation` | `Platform.Authentication` (+ `Platform.Authentication.Redis` — мгновенный отзыв) |
| Вызовы сервис сервису | роль `platform-service` из токена Identity | свой ключ каждому сервису (`service-tag`, `service-content`, …; токен по `client_credentials`) |
| Профиль пользователя | сообщения RabbitMQ от AuthService | события сервиса входа вебхуком: `user.created` → профиль, `user.blocked` → блокировка (подписка `/auth/admin/subscriptions`) |

В коде проекта поменялось: подключение пакетов и три строки регистрации в `Shared/Authentication`, провайдер NextAuth
на `oidc` (роли из claim `role`), override-файл Compose с `AUTHENTICATION__*`. Роли и права остались в коде проекта.

Запуск: `samples/education/apply.sh` (realm, приложения, роли проекта, ключи, подписка на события, `.env`-блок для проекта; с
`EDUCATION_ENV_FILE=<.env проекта>` пишет его сам), затем сервисы проекта через свой `docker-compose.keycloak.yml` (профили `infra`,
`app`, `frontend`). Проверка — `scripts/keycloak/check-education-platform.sh` (95 проверок: токены всех ключей, вход PKCE, изоляция
проектов, вызовы настоящих сервисов, события, вход в Chrome через `bun`).

Что надо знать, если у вас похоже:
- сервисы проекта проверяют адресата (`aud`): ключу нужно право в том приложении, чьё имя они ждут (`education:internal.access`),
  иначе все вызовы между сервисами — 401;
- их внутренние endpoint'ы проверяют роль `platform-service` в токене ключа — её добавляет маппер Keycloak, привязанный к клиенту
  ключа; ключ, выданный заново, приходит без маппера (запустить `apply.sh` снова);
- роли приложения называются так, как их знает код проекта (`platform-participant` … `platform-owner`) — иначе токен принят, а прав нет;
- события: сервис, которому нужны `user.created` и `user.blocked`, подписывается на `…/auth/events` через пакет `Platform.AuthService.Events` ([events.md](events.md))
  (ключ подписи — из подписки, показывается один раз); в Docker сервису входа проекта нужны `Events:AllowHttp` и `Events:AllowPrivateAddresses`;
- собственная сборка проекта с именем `Authentication` не конфликтует с пакетом (имя сборки пакета — `Platform.Authentication`),
  а проверки здоровья пакета не занимают общее имя `redis` (`token-revocation-redis`).
Подробно — [pitfalls.md](tech/pitfalls.md#существующий-проект-education-platform).

## Частые ошибки

| Что видно | Причина |
|---|---|
| 401 у сервиса на каждый запрос | `Audience` не код приложения или токен из другого realm |
| 401 у внутреннего сервиса на запрос по ключу | ключу не выдано право в этом приложении (шаг 6) |
| 403 при старте сервиса в логе каталога | ключу не выдан `service.catalog.declare` или код ключа не совпадает с кодом приложения |
| Человек вошёл, а прав нет | у приложения нет роли по умолчанию (`add-app.py --default-role`) или в ней нет прав |
| После перевыпуска сервис не шлёт запросы | старый секрет в настройках; с секретом в файле — записать новый в файл |
| Опасное действие проходит без подтверждения | пакет `Platform.Authentication` старый (claim `step_up` не читается) или у права нет уровня (`StepUpLevels.RECENT` в `AddAppCatalog`); токен выдан до усиления — до 15 минут |
| 401 `auth.step_up_required` по кругу после возврата со входа | уровень `second-factor`, а человек вошёл без фактора (есть только ключ доступа, вход паролем); для `recent` — клиент не отправляет человека на повторный вход (`confirmStepUp()`) |
| Пакет обновили, а изменений нет | одна и та же версия пакета в кэше NuGet — собирать через `pack.sh` и `platform-version.props` |
