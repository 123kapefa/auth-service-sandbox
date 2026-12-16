# Окружения: Development, Docker, Production

Код один, отличаются только значения настроек. Окружение выбирает переменная `ASPNETCORE_ENVIRONMENT`.

| Окружение | Где работает сервис | Адрес | Кто задаёт окружение |
|---|---|---|---|
| `Development` | на машине, `dotnet run`; база — в Docker | http://localhost:5080 | `Properties/launchSettings.json` |
| `Docker` | контейнер `auth-service` в compose | http://localhost:8080 | `compose.yaml` |
| `Production` | прод: `deploy/compose.yaml` на одной машине или Helm-чарт в Kubernetes (в песочнице — стенд из образов и kind) | домен проекта, https на прокси или Ingress | `deploy/.env` или values чарта |

## Как .NET собирает настройки

Слои, каждый следующий перекрывает предыдущий:

1. `appsettings.json` — общая база для всех окружений.
2. `appsettings.{Окружение}.json` — только текущего окружения. Остальные файлы лежат в образе, но не читаются.
3. Переменные окружения: `ConnectionStrings__AuthDb=...` перекрывает `ConnectionStrings:AuthDb`
   (двойное подчёркивание = двоеточие, элемент массива — `__0`, `__1`).
4. Аргументы командной строки.

Ловушка: `dotnet run` без профиля запуска стартует как **Production**. Профиль с `Development` лежит в
`src/AuthService.Api/Properties/launchSettings.json` (в образ не попадает).

## Что куда класть

| Что | Куда | Пример |
|---|---|---|
| Несекретное и общее для всех | `appsettings.json` | уровни логов по умолчанию |
| Несекретное, своё у окружения | `appsettings.{Окружение}.json` | `AllowedHosts` прода, подробные логи в Development |
| Секреты | **только** переменные окружения из хранилища секретов ([secrets.md](secrets.md)) | `ConnectionStrings__AuthDb` (внутри пароль) |
| Разное у разных копий одного окружения | переменные окружения | домен и база конкретного прод-контура |

Исключение — **Development**: dev-плейсхолдеры (`development-only`) допустимы прямо в файле, как и в `.env.example`.
В файл попадает только то, что читает код: настройка без кода — мёртвая строка, которая вводит в заблуждение.

## Настройки и их значения

| Настройка | Кто читает | Development | Docker | Production |
|---|---|---|---|---|
| `ConnectionStrings:AuthDb` | Infrastructure; без неё сервис не стартует | в файле, `localhost:5432` | из `compose.yaml` (`.env`), `postgres:5432` | переменная окружения |
| `ConnectionStrings:Redis` | мгновенный отзыв токенов (`Shared/Authentication.Redis`); `host:port[,user=…,password=…]` ([ACL](#redis-пользователи)); без неё сервис не стартует | в файле, `localhost:6379` | из `compose.yaml`, `redis:6379` | переменная окружения |
| `Keycloak:CatalogCacheSeconds` | срок кэша каталога приложений (роли, права, состав ролей), секунды; 0 — кэша нет; изменение каталога через сервис сбрасывает его сразу, в обход сервиса — видно через срок | `30` | `30` | переменная окружения `Keycloak__CatalogCacheSeconds` |
| `TokenRevocation:TokenLifetime` / `LocalCache` | сколько хранить отметку / кэш проверки в памяти | по умолчанию в коде: 16 мин / 2 с | так же | так же; `LocalCache` держать короткой |
| `AllowedHosts` | ASP.NET Core; чужой `Host` → 400 | `*` (база) | `*` (база) | `auth-sandbox.example;localhost` |
| `ForwardedHeaders:TrustedNetworks` | `ForwardedHeadersConfiguration` | по умолчанию в коде: `172.16.0.0/12`, `127.0.0.0/8` | так же | так же; задать, если прокси в другой сети |
| `Authentication:Authority` | проверка токенов (`iss`) | `http://localhost:8180/realms/sandbox` | так же | `https://id.auth-sandbox.example/realms/sandbox` |
| `Authentication:MetadataAddress` | откуда брать ключи | — (из Authority) | `http://keycloak:8180/.../openid-configuration` | задать, если сервер входа доступен по внутреннему адресу |
| `Authentication:Audience` | проверка токенов (`aud`) | `sandbox-api` (база) | так же | так же |
| `Authentication:RequireHttpsMetadata` | https для discovery | `false` | `false` | `true` (по умолчанию) |
| `Keycloak:ClientId` / `ClientSecret` | клиент входа `sandbox-bff` | `sandbox-bff` / dev-заглушка в файле | так же / из хранилища (или `.env`) через compose | так же / только переменная `Keycloak__ClientSecret` |
| `Keycloak:PreviousClientSecret` | прежний секрет — только на время смены ([secrets.md](secrets.md#секрет-bff)) | — | так же | так же |
| `DataProtection:Certificate` / `CertificatePath`, `CertificatePassword` | сертификат ключей DataProtection: PFX в base64 или файл | — (ключи не шифруются) | из хранилища; без него ключи не шифруются | обязателен (`RequireCertificate`) |
| `DataProtection:PreviousCertificate*` | прежний сертификат — только на время смены ([secrets.md](secrets.md#сертификат-dataprotection)) | — | так же | так же |
| `DemoPage:Enabled` | демо-страница разработчика `/dev/` | `true` | `true` | нет: `/dev/` — 404, включить нельзя (старт остановится) |
| `Metrics:Port` | порт метрик Prometheus (`/metrics`, наружу не публикуется); `0` — выключено ([monitoring.md](monitoring.md)) | `0` | `9100` (на хосте — `127.0.0.1`) | `9100` (по умолчанию) |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | адрес OTLP-коллектора для трасс; пусто — spans никуда не уходят ([monitoring.md](monitoring.md#логи-и-сквозная-трассировка)) | — | `AUTH_OTEL_ENDPOINT` (пусто) | `AUTH_OTEL_ENDPOINT` / `tracing.otlpEndpoint` |
| `Logging:Console` | формат журнала: JSON (в Docker и Production), текст (Development) | текст | JSON | JSON |
| `Cookies:Secure` | cookie входа (только для хоста сервиса входа, `Domain` нет); `true` — имена `__Host-accessToken`/`__Host-refreshToken` | `false` | `false` | `true` |
| `ReturnUrls:AllowedOrigins` | куда вернуть после входа | `localhost:5080/3000/5173` | `localhost:8080/3000/5173` | приложения платформы |
| `Logging:LogLevel` | ASP.NET Core | Debug | Debug для `AuthService`, фреймворк — Warning | Warning |
| `TokenRevocation:OnStoreFailure` | что делать, когда Redis с отметками отзыва недоступен: `Open` / `Closed` | `Open` | `Open` | `Open` по умолчанию; `Closed` — см. «Сбои Redis и капчи» |
| `KC_SPI_…_CAPTCHA_ON_OUTAGE` (Keycloak) | что делать, когда SmartCaptcha недоступна: `pass` / `reject` | `pass` | `pass` | `pass` по умолчанию; `reject` — см. ниже |
| `KC_SPI_…_ALLOW_STUBS` (Keycloak) | разрешить заглушки стенда (`CAPTCHA_STUB`, `PHONE_STUB`) вне `start-dev` | — (в `start-dev` не нужен) | — | нет: заглушка в бою останавливает старт Keycloak |

## Сбои Redis и капчи: открыто или закрыто

Две защиты зависят от внешней системы. Когда она недоступна, нужно выбрать: **не мешать входу** (открыто) или **не терять защиту**
(закрыто). Оба режима явные настройки, по умолчанию — «открыто», как было.

| Что недоступно | Открыто (по умолчанию) | Закрыто |
|---|---|---|
| **Redis с отметками отзыва** (`TokenRevocation:OnStoreFailure`) | токен пропускается (он живёт не дольше 15 минут), в лог — предупреждение. Вход и API работают, но **отзыв на это время не действует**: заблокированный или разлогиненный человек ещё входит | `Closed`: токен не принимается, ответ **503** с `Retry-After: 5` и кодом `auth.revocation_unavailable`. Отзыв не обойти, но недоступность Redis кладёт и API |
| **Яндекс SmartCaptcha** (`CAPTCHA_ON_OUTAGE`) | `pass`: капча считается пройденной, лимиты кодов действуют (так советует Яндекс) | `reject`: капча не пройдена, пока сервис недоступен; там, где лимиты требуют капчу, код не отправляется |

Как выбрать: если важнее непрерывность входа — «открыто» (токены и так живут 15 минут, а лимиты остаются). Если отзыв — требование безопасности
(например, блокировка должна действовать немедленно всегда) — «закрыто», но держите Redis отказоустойчивым (реплики, управляемая база).
Ошибка в значении (`Clsed`, `closed` для капчи) останавливает старт, а не молча остаётся «открыто». Метрика отказов капчи — `platform_code_captcha_unavailable_total`.

**Заглушки стенда** (`CAPTCHA_STUB`: капча «галочкой»; `PHONE_STUB`: коды в лог) работают только в `start-dev` или с явным `ALLOW_STUBS=true`
(kind и закрытый стенд). Перенесённый в бой флаг без разрешения останавливает старт Keycloak с понятным сообщением.

## Redis: пользователи

В Redis лежат отметки отзыва токенов (ключи `auth:revoked:*` и `auth:changed:*`) и ходят сообщения реплик сервиса об изменении каталога приложений (канал `auth:catalog:changed`: в сообщении только client_id приложения; сбрасывает кэш каталога на всех репликах, [ADR 0021](tech/adr/0021-app-catalog-cache.md)). Писать отметки должен только сервис входа; сервисам проекта
(пакет `Platform.Authentication.Redis`) нужно только читать. Если Redis общий и без пользователей, любой сервис проекта может стереть отметки
(`DEL`, `FLUSHALL`) или выставить фальшивые — и мгновенный отзыв перестанет работать. Поэтому:

- пример в [`deploy/redis/redis.conf.example`](../deploy/redis/redis.conf.example): `default` выключен, `auth-service` читает и пишет только эти ключи и канал сообщений (`publish`, `subscribe`; без этих прав кэш каталога на других репликах сбросится через срок (30 с), а не сразу — даже при изменении через сервис; выдачу ролей и правку составов кэш не касается),
  `project-readonly` только читает (`MGET`, `GET`, `PING` и то, что клиент делает при подключении). Пароли замените и держите в хранилище секретов;
- сервис входа: `ConnectionStrings__Redis=host:6379,user=auth-service,password=…` (в Helm — `redisFromSecret: true` и ключ `AUTH_REDIS` в Secret);
- сервисы проекта: то же с пользователем `project-readonly`;
- пример проверяется тестом на настоящем Redis (`RedisAclTests`): запись, `DEL`, `FLUSHALL`, `KEYS` и чужие ключи у `project-readonly` — отказ; сообщения канала доходят до всех реплик сервиса, а в чужие каналы сервис писать не может.

## Прокси к Keycloak: что пускать наружу

Снаружи Keycloak нужен только realm проекта и ресурсы тем. Realm master (`/realms/master`, вход мастер-админа) и `/admin`
(мастер-админка) наружу не отдаются: мастер-админ — это все проекты сразу, и пароль, открытый в интернет, можно перебирать.
Прокси пускает **только** `/realms/<код проекта>` и `/resources`, остальное отвечает 404, не доходя до Keycloak. Готовые
примеры — [nginx](../deploy/proxy/nginx.conf.example) и [Caddy](../deploy/proxy/Caddyfile.example): замените
`id.shop.example.com` и `shop` (код проекта). Правило писать от разрешённого, а не от запрещённого, и без `*` на конце
(`/realms/shop*` открыл бы `/realms/shop-test`).

К мастер-админке ходят с машины развёртывания: напрямую на `127.0.0.1:<AUTH_KEYCLOAK_PORT>` или через SSH-туннель
(в Kubernetes — `kubectl port-forward`). Свой прокси (Traefik, HAProxy, облачный балансировщик) проверьте матрицей обходов:

```bash
PUBLIC=https://id.shop.example.com REALM=shop scripts/keycloak/check-public-paths.sh
```

Скрипт шлёт около сорока путей как есть (`..`, `%2e`, `%2f`, двойное кодирование, `//`, регистр, `;`, `/admin`) и требует
4xx без признаков master; для контроля `DIRECT=http://127.0.0.1:8180` покажет, что напрямую те же пути отвечают. Примеры
nginx и Caddy и Ingress чарта проходят её в CI на каждый релиз. Встроенную защиту Keycloak от перебора пароля у realm
master мы не включаем: пока она включена, параллельные входы мастер-админа (скрипты, мигратор) отклоняются как
«пользователь временно заблокирован». Ограничение частоты запросов к `/realms/<код>` — на прокси: в примере nginx
оно есть (`limit_req`, 10 запросов в секунду с адреса, 429 сверх), у Caddy без плагина такого нет — ставьте лимит перед ним; решение и что отвергли — [ADR 0014](tech/adr/0014-master-realm-closed-at-proxy.md).

## Лимиты на запросы к сервису

Сервис сам ограничивает частоту нескольких групп запросов — тех, что открыты без входа или тянут за собой Keycloak и базу:

| Адрес | Считается по | По умолчанию |
|---|---|---|
| `GET /auth/login` (начало входа) | IP клиента | 30 в минуту |
| `POST /auth/refresh` (обновление токенов) | IP клиента | 120 в минуту |
| `/auth/invite/*` (ссылки приглашений сотрудников) | IP клиента | 20 в минуту |
| `/auth/services/*` (API для сервисов проекта) | ключу сервиса (`client_id` из токена) | 600 в минуту на ключ |
| `/auth/services/*` без действующего токена сервиса | IP клиента | 30 в минуту |
| `GET /me/data-export` (выгрузка данных человека) | человеку (`sub` из токена; без токена — IP) | 5 в час |
| `POST` и `DELETE /me/account-deletion` (запрос и отмена удаления аккаунта) | человеку (без токена — IP) | 5 в минуту |
| `POST /auth/first-setup` (отправка формы первичной настройки, [ADR 0035](tech/adr/0035-first-admin-setup.md)) | IP клиента | 5 в час |

Сверх лимита — `429` с заголовком `Retry-After` (секунды до следующей попытки; с запасом — не больше окна) и обычным телом ошибки (`type: RATE_LIMIT`, `code: auth.rate_limited`, `traceId`).
Окно скользящее: 30 в минуту — это не «30 в начале каждой минуты». Остальные адреса сервиса (`/me/`, кроме выгрузки данных и запроса и отмены удаления; админка; `/health/*`) не ограничиваются, как и чтение состояния удаления (`GET /me/account-deletion`); пароли и коды на
телефон ограничивают Keycloak и прокси (выше).

Пороги — секция `RateLimiting` (`appsettings.json`) или переменные окружения (в Kubernetes — `service.extraEnv` чарта):

```
RateLimiting__Enabled=true                      # false выключает все лимиты
RateLimiting__Login__PermitLimit=30             # запросов за окно; 0 — без лимита этой группы
RateLimiting__Login__WindowSeconds=60           # окно, 1…86400 секунд
RateLimiting__Refresh__PermitLimit=120          # …Refresh, Invite, Services, ServicesAnonymous, DataExport, AccountDeletion — так же
```

Умолчания `DataExport` — `PermitLimit` 5 и `WindowSeconds` 3600, `AccountDeletion` — 5 и 60, `ExternalLogin` (настройка и проверка Госуслуг из админки, на человека) — 10 и 60. **Лимит считается в памяти процесса**: при N репликах реально 5·N выгрузок в час на человека, общего потолка нет.
Неверное значение (меньше нуля, окно вне 1…86400) останавливает старт сервиса. Подберите пороги под нагрузку: за одним NAT (офис, мобильный оператор) живут
многие люди с одним IP, а сервис с большим потоком проверок доступа упирается в 600 в минуту на ключ — ему поднимите лимит `Services`.

**Настоящий IP клиента.** За прокси сервис берёт IP из `X-Forwarded-For` только от доверенных сетей (`ForwardedHeaders:TrustedNetworks`, выше). Если прокси не
доверенный, все клиенты выглядят одним адресом прокси и делят один лимит: один перебор остановит вход всем. Проверьте после настройки прокси: запросы к `/auth/login` с
разных адресов не должны делить один счёт (`check-rate-limits.sh` проверяет это на стенде). IPv6-клиенты считаются по сети `/64`: иначе один хост занимал бы миллиарды адресов. Заголовок от недоверенного источника
игнорируется — подменой адреса лимит не обойти.

Отказы видны в метрике `auth_rate_limited_total{policy}` (`login`, `refresh`, `invite`, `services`, `services_anonymous`, `data_export`, `account_deletion`, `external_login`); адресов и ключей в метках нет. Решение и что отвергли —
[ADR 0019](tech/adr/0019-rate-limits.md). Проверка на стенде: `scripts/keycloak/check-rate-limits.sh`.

## События, очередь доставки и приглашения

Сервис кладёт события для подписчиков в очередь (таблица `auth.outbox_messages`) и доставляет их фоновым процессом; настройки — секции `Events`, `Outbox`, `Invitations`.
Задаются файлом `appsettings.json` или переменными окружения (`Events__AllowHttp=true`; в Kubernetes — `service.extraEnv`). Значения по умолчанию — из кода; в `appsettings.json` лежат только
`Events` и `Invitations` с теми же числами. Что такое события и подписки — [events.md](events.md).

| Настройка | По умолчанию | Смысл |
|---|---|---|
| `Events:AllowHttp` | `false` | разрешить адреса подписок по `http`. В бою нельзя: подпись защищает от подделки, но не от чтения. Стенд и разработка |
| `Events:AllowPrivateAddresses` | `false` | разрешить адреса во внутренних сетях (localhost, 10.x, 172.16–31.x, 192.168.x). Включают, когда получатели живут во внутренней сети; адреса канала связи (169.254.x — метаданные облака), неопределённые и multicast закрыты всегда |
| `Events:TimeoutSeconds` | `10` | сколько ждать получателя: соединение и ответ вместе (в пределах 1–60) |
| `Events:MaxResponseBytes` | `65536` | сколько байт ответа читать; тело ответа никуда не записывается |
| `Events:KeycloakPollSeconds` | `15` | как часто опрашивать журнал событий Keycloak (создан, удалён, сменил почту); `0` — не опрашивать, события Keycloak подписчикам не пойдут |
| `Events:KeycloakOverlapMinutes` | `10` | насколько назад перечитывать журнал Keycloak (перекрытие опросов; повторов нет — события различаются по отпечатку) |
| `Events:KeycloakMaxPages` | `20` | сколько страниц по 100 событий читать за один опрос: потолок на всплеск; больше — самые старые события окна теряются ([events.md](events.md#ограничения)) |
| `Events:ProcessedRetentionDays` | `30` | сколько дней помнить, что событие Keycloak уже взято (отпечатки в базе); опрос читает только окно перекрытия, так что запас большой |
| `Outbox:PollSeconds` | `2` | как часто смотреть очередь, когда она пуста |
| `Outbox:BatchSize` | `50` | сколько сообщений брать за круг |
| `Outbox:LeaseSeconds` | `60` | сколько взявший сообщение экземпляр держит его; упал — по истечении возьмёт другой |
| `Outbox:MaxAttempts` | `30` | после стольких неудач сообщение «мёртвое»: остаётся в базе, порядок его не ждёт, повторов нет |
| `Outbox:InitialBackoffSeconds` | `5` | пауза после первой неудачи; дальше удваивается (±20 % разброса) |
| `Outbox:MaxBackoffSeconds` | `3600` | потолок паузы. С умолчаниями 30 попыток занимают около 20 часов |
| `Outbox:RetentionDays` | `7` | сколько дней хранить доставленные сообщения |
| `Outbox:DeadRetentionDays` | `90` | сколько дней хранить «мёртвые»: в них содержимое событий о людях, разобрать нужно раньше |
| `Invitations:DefaultDays` | `7` | срок ссылки приглашения, если админ не указал |
| `Invitations:MaxDays` | `30` | самый долгий срок, который можно указать |
| `OpenApi:ServeGenerated` | `false` | отдавать ещё и описание API, собранное «на лету» (`/openapi/generated/v1.json`); для тестов и `scripts/api/update-openapi.sh`, в бою не включают. Закоммиченное описание `/openapi/v1.json` отдаётся всегда ([embedding-guide.md](embedding-guide.md#9-события-клиент-для-браузера-описание-api)) |

Лимит открытия ссылок приглашений — `RateLimiting:Invite` ([выше](#лимиты-на-запросы-к-сервису)).

**В поставке.** `deploy/compose.yaml` и чарт Helm этих настроек отдельно не выводят: значения по умолчанию подходят для боя, нужное — через `service.extraEnv` чарта или переменные сервиса.
В бою оставьте `Events:AllowHttp` и `Events:AllowPrivateAddresses` выключенными, если получатели доступны по https из внешней сети; получателям внутри сети включите второе (http — только если без https никак).
**Стенд песочницы** (`compose.yaml` в корне) включает оба и ставит опрос Keycloak раз в 5 секунд: `AUTH_EVENTS_ALLOW_HTTP`, `AUTH_EVENTS_ALLOW_PRIVATE`, `AUTH_EVENTS_POLL_SECONDS` — чтобы проверка доставки
(`scripts/keycloak/check-events.sh`) попадала на приёмник в сети compose.

**Несколько экземпляров сервиса.** Очередь рассчитана на реплики: каждое сообщение берёт один экземпляр (аренда `Outbox:LeaseSeconds`), порядок «подписка + человек» сохраняется; опрос Keycloak
ведёт каждая реплика, а повторов нет за счёт отпечатков в общей базе. Ключи подписок зашифрованы DataProtection: все реплики должны использовать одни и те же ключи и сертификат
([secrets.md](secrets.md#сертификат-dataprotection)), иначе доставка вебхука не сможет расшифровать ключ подписи.

## Усиление входа: уведомления, утёкшие пароли, второй фактор, step-up

Что это для людей и админов — [login-hardening.md](login-hardening.md). Настройки сервиса — `appsettings.json` или переменные окружения (`Notifications__NewDeviceMaxPerDay=5`; в Kubernetes — `service.extraEnv`).

### Уведомления о входе с нового устройства

| Настройка | По умолчанию | Смысл |
|---|---|---|
| `Notifications:NewDeviceMaxPerDay` | `5` | сколько уведомлений в скользящие сутки одному человеку; от 0 до 100, **`0` — уведомления выключены в проекте целиком** (у человека пропадает карточка). Вне границ сервис не запустится |
| `Notifications:FirstLoginGraceHours` | `1` | аккаунт младше стольких часов без входов в окне хранения устройств (`Retention:LoginDeviceDays`) — регистрация или первый вход, письма нет; старше — вход считается входом с нового устройства. От 0 до 8760 (год) |
| `Notifications:PublicBaseUrl` | пусто (на стенде `http://localhost:8080`) | публичный адрес сервиса входа, `https://id.example.com`: от него строится ссылка «Устройства» в письме. Без пути, логина и пробелов; `http` только для localhost, иначе сервис не запустится. Пусто — берётся адрес запроса, но только если он есть в `ReturnUrls:AllowedOrigins`, иначе письмо без ссылки |

Адрес нужен потому, что заголовок `Host` присылает клиент: подставленный им чужой домен попал бы в письмо человеку. В `deploy/compose.yaml` настройка выведена как `AUTH_PUBLIC_BASE_URL` (в `deploy/.env.example` её нет — добавьте в `.env`),
в чарт Helm не выведена — через `service.extraEnv` (`Notifications__PublicBaseUrl`). Письма идут через почту проекта и плагин Keycloak; SMS — из дневного бюджета кодов.

### Проверка паролей по базам утечек (Keycloak)

| Настройка | По умолчанию | Смысл |
|---|---|---|
| `KC_SPI_PASSWORD_POLICY__PLATFORM_PWNED__API_URL` | `https://api.pwnedpasswords.com` | адрес сервиса Have I Been Pwned (k-анонимность: наружу — 5 символов хеша) или его зеркала; **`off`** — проверка выключена, внешних вызовов нет. Пустое значение Keycloak считает «не задано» и включает настоящий сервис; значение, не похожее на адрес `http(s)`, — ERROR в журнале и проверка выключена |
| `AUTH_PWNED_API_URL` | как выше | то же в `deploy/compose.yaml` и `deploy/.env.example`; в Helm — `keycloak.pwnedApiUrl` |
| `PWNED_API_URL` | `http://pwned-stub:8191` | только стенд песочницы (`compose.yaml` в корне): заглушка `pwned-stub`; пароль `Passw0rd-leaked-for-tests!` в ней «утёк» |

Стенд в kind выключает проверку (`pwnedApiUrl: "off"` в `scripts/k8s/kind-values.yaml`): у него нет заглушки, а пароли песочницы есть в настоящих утечках.

### Подтверждение действий (step-up)

| Настройка | По умолчанию | Где | Смысл |
|---|---|---|---|
| `StepUp:RecentMinutes` | `5` | настройки **сервиса приложения** (пакет `Platform.Authentication`), не сервиса входа | вход не старше стольких минут для прав с подтверждением; от 1 до 1440, иначе сервис приложения не запустится (0 сделал бы любой вход «несвежим», человек ходил бы по кругу). В `samples/shop` — `StepUp__RecentMinutes` (`SHOP_STEP_UP_MINUTES`) |

В токен срок не кладётся: смена срока не требует нового токена. Сервис входа свои чувствительные действия по-прежнему проверяет «вход не старше 5 минут» (общая константа, настройкой не меняется).

### Настройки проекта, которые хранит Keycloak

Задаются в админке («Вход и коды»), напрямую их не правят.

| Что | Где хранится | По умолчанию |
|---|---|---|
| второй фактор для администраторов | атрибут realm `platform.mfa.admin-required` (`true`; нет атрибута — выключено) | выключено; миграция 9 только включает действие входа |
| проверка паролей по утечкам | политика паролей realm, правило `platformPwned(on)` | включена после миграции 10 и в новых проектах |
| уведомления о входе с нового устройства у человека | атрибут пользователя `new_device_notices` (`off` — выключил; нет атрибута — включено) | включено |
| подтверждение права (step-up) | атрибуты роли-права клиента: `stepUp` (из кода приложения) и `stepUpAdmin` (усиление админом) | нет |

## Персональные данные: сроки хранения, удаление аккаунта, согласие

Что это за данные и как выполняются запросы людей — [personal-data.md](personal-data.md); решения — [ADR 0027–0029](tech/adr/README.md). Настройки сервиса — `appsettings.json` или переменные окружения
(`Retention__AuditDays=365`; в Kubernetes — `service.extraEnv`). Сроки по умолчанию — **предложенные, не юридические**: по ним ждём решения юриста. `deploy/compose.yaml` и чарт Helm этих настроек отдельно не выводят —
значения по умолчанию действуют, нужное задавайте через `service.extraEnv` или переменные сервиса.

**Сроки хранения и очистка** — секция `Retention`. Срок в днях; `0` — этот вид не чистить; отрицательное значение или больше 36500 — сервис не запустится.

| Настройка | По умолчанию | Смысл |
|---|---|---|
| `Retention:AuditDays` | `365` | журнал действий (`auth.audit_entries`), от времени записи |
| `Retention:LoginDeviceDays` | `180` | устройства входа (`auth.login_devices`), от начала сессии |
| `Retention:InvitationDays` | `90` | приглашения в конечных статусах (принято, отозвано, просрочено); ожидающие не удаляются |
| `Retention:AccountDeletionDays` | `90` | завершённые и отменённые запросы на удаление аккаунта, от завершения |
| `Retention:AccountDeletionBlockedDays` | `180` | остановленные запросы (человек — последний админ), от остановки |
| `Retention:RunEveryMinutes` | `60` | как часто запускать очистку; `0` выключает (не больше 43200). Первый запуск — сразу после старта |
| `Retention:RunEverySeconds` | `0` | если больше 0 — берётся вместо минут (не больше 2592000); для стенда и проверок, в бою не нужен |
| `Retention:BatchSize` | `1000` | сколько строк удалять за один запрос; очистка повторяет, пока строки есть (не меньше 1) |

Сроки очереди и принятых событий не дублируются: `Outbox:RetentionDays` (7) и `Outbox:DeadRetentionDays` (90) — выше, `Events:ProcessedRetentionDays` (30) — тоже выше. Срок событий входа Keycloak задаёт сам
realm (`eventsExpiration`, в шаблоне — 30 дней); сервис его не меняет, а показывает на странице «Хранение данных».

**Первичная настройка** — секция `FirstSetup` ([ADR 0035](tech/adr/0035-first-admin-setup.md)). Пока в проекте нет админа, сервис при старте выпускает одноразовый код и печатает его в журнал (`docker compose logs auth-service`, `kubectl logs`); значения по умолчанию боевые, менять нужно только на стенде.

| Настройка | По умолчанию | Смысл |
|---|---|---|
| `FirstSetup:Enabled` | `true` | `false` — кода нет, первого админа создаёт `scripts/project/add-admin.py` |
| `FirstSetup:AllowWithExistingPeople` | `false` | выпускать код и там, где в проекте уже есть люди, но нет админа с прямой ролью `admin`. По умолчанию нет: там админы обычно получают роль через группу, и вход нельзя уводить на настройку. Включают на стенде |
| `FirstSetup:CodeLifetimeHours` | `24` | сколько часов действует код с каждого старта сервиса (от 1 до 168) |
| `FirstSetup:MaxAttempts` | `20` | сколько проверок кода допускается с выпуска (верные тоже); потом до перезапуска код не принимается (от 3 до 100) |
| `FirstSetup:RetryEverySeconds` | `15` | как часто повторять при старте, пока Keycloak не ответил |
| `FirstSetup:MaxStartupAttempts` | `40` | сколько раз повторять; потом режим настройки не включается до следующего запуска |

**Удаление аккаунта** — секция `AccountDeletion`:

| Настройка | По умолчанию | Смысл |
|---|---|---|
| `AccountDeletion:GraceDays` | `14` | сколько дней после запроса аккаунт работает и удаление можно отменить (меньше 1 считается как 1) |
| `AccountDeletion:PollSeconds` | `60` | как часто обработчик ищет запросы с вышедшим сроком; `0` выключает фоновое удаление — запросы копятся |
| `AccountDeletion:BatchSize` | `20` | сколько запросов брать за круг |
| `AccountDeletion:LeaseSeconds` | `300` | сколько взявший запрос экземпляр держит его; упал — по истечении возьмёт другой |

Лимиты запроса и отмены удаления и выгрузки данных — `RateLimiting:AccountDeletion` и `RateLimiting:DataExport` ([выше](#лимиты-на-запросы-к-сервису)).

**Согласие на обработку** — настройки не в конфигурации сервиса, а в **атрибутах realm** (меняются админкой «Согласие» или `PUT /auth/admin/consent-settings`, право `sign-in.manage`):

| Атрибут realm | По умолчанию | Смысл |
|---|---|---|
| `platform.consent.enabled` | нет (выключено) | спрашивать ли согласие при входе |
| `platform.consent.version` | — | версия документа (до 64 символов); сменили — все согласятся заново |
| `platform.consent.url` | — | ссылка на документ, только `https://` |
| `platform.consent.text` | — | текст над кнопками (до 2000 символов), необязательно |

У человека — атрибуты `platform.consent.version`, `.at`, `.channel` (пишет только плагин). Включено, а версии или ссылки нет — согласие тихо не запрашивается (предупреждение в журнале Keycloak).

**Журнал событий Keycloak** — слушатель realm `platform-event-log` (миграция realm 0007, [migrations.md](migrations.md#настройки-проектов-realm)): в журнал Keycloak не попадают логин и IP. Срок самих событий —
`eventsExpiration` realm.

**Стенд песочницы** (`compose.yaml` в корне) ускоряет фоновые процессы, чтобы проверки не ждали сутки: `AUTH_ACCOUNT_DELETION_POLL_SECONDS` (`AccountDeletion__PollSeconds`, по умолчанию 5 — на стенде; в бою 60),
`AUTH_RETENTION_RUN_EVERY_SECONDS` (`Retention__RunEverySeconds`, 5) и `AUTH_RETENTION_RUN_EVERY_MINUTES` (`Retention__RunEveryMinutes`, 60), `AUTH_RATE_LIMIT_ACCOUNT_DELETION` (`RateLimiting__AccountDeletion__PermitLimit`,
на стенде 100000). Срок удаления на стенде тоже 14 дней: `check-account-deletion.sh` сдвигает его в базе. Сами сроки хранения на стенде — из `appsettings.json`; лимит выгрузки данных стенд не поднимает.

## Несколько проектов и вход для сотрудников

Секции `Installation` и `StaffDirectory` (в Compose — `AUTH_STAFF_*`, по умолчанию выключено; добавление проекта печатает значения, [projects-and-staff.md](projects-and-staff.md)):

| Настройка | Что делает |
|---|---|
| `Installation__Role` | `Project` (по умолчанию) или `Staff` — экземпляр входа сотрудников |
| `Installation__StaffLogin` | админка проекта входит через вход сотрудников; `AUTH_STAFF_LOGIN` |
| `FirstSetup__Enabled` (`AUTH_FIRST_SETUP_ENABLED` в `deploy/compose.yaml`) | `true`; у проекта со входом сотрудников `false` (`add-project.py` прописывает сам, для `--existing` печатает значение для `.env`) |
| `Installation__Projects__N__Code/Name/Url` | список проектов для переключателя; у действующего сервиса его пишет `add-project.py --existing` в `installation-projects.env` (основной `compose.yaml` читает файл сам), у экземпляров проектов — `projects/<код>/compose.yaml` |
| `StaffDirectory__ServiceUrl`, `TokenUrl`, `ClientId`, `ClientSecret` | узкий ключ «пригласить коллегу» к сервису входа сотрудников |

## Почему у Development и Docker разные адреса

Внутри контейнера `localhost` — это сам контейнер. Поэтому:

- **Development**: сервис на машине ходит в Postgres через проброшенный порт `localhost:${POSTGRES_PORT:-5432}`;
- **Docker**: сервис в контейнере ходит к соседям по имени сервиса compose — `postgres:5432`.

То же с Keycloak: браузер и `iss` в токенах — `http://localhost:8180` (`Authentication:Authority`), а контейнер
скачивает ключи с `http://keycloak:8180` (`Authentication:MetadataAddress`). Подробно —
[tech/pitfalls.md](tech/pitfalls.md#realm-и-keycloak).

## Запуск

**Development** — база, Redis и миграции в Docker, сервис на машине (удобно для отладки):

```bash
docker compose up -d --wait postgres redis
```

```bash
docker compose up auth-migrator
```

```bash
dotnet run --project src/AuthService.Api
```

Если порт 5432 занят, поменяйте `POSTGRES_PORT` в `.env` **и** порт в `appsettings.Development.json`.

**Docker** — всё в контейнерах:

```bash
docker compose up -d --build --wait auth-service
```

Мигратор (`efbundle` из образа сервиса) применяет миграции и завершается; в Docker сервис ждёт его успеха сам — и успеха
мигратора настроек проектов (`realm-migrator`, после Keycloak). Подробно, с резервными копиями — [migrations.md](migrations.md).
Back-channel logout Keycloak в Development не работает: Keycloak из контейнера зовёт `auth-service:8080`.

**Production** — образы релиза из реестра, не сборка ([release.md](release.md)). В файле нет ни одного секрета. Без строк подключения сервис не стартует:
`ConnectionStrings:AuthDb is required.`, `ConnectionStrings:Redis is required.` Миграции — тем же `efbundle`
отдельным шагом развёртывания до старта сервиса, перед ним — резервная копия базы ([migrations.md](migrations.md)).

Проверка: `curl http://localhost:<порт>/health/ready` → `Healthy`.

## Production в Kubernetes

Чарт `deploy/helm/platform-auth` задаёт настройки сервиса переменными окружения из values, секреты — из Secret,
который пишет оператор Infisical ([kubernetes.md](kubernetes.md#секреты)). `appsettings.Production.json` из образа
читается, но всё своё у проекта приходит из values:

| Настройка | Откуда в Kubernetes |
|---|---|
| `ConnectionStrings:AuthDb` | `database.*` и `AUTH_DB_PASSWORD` из Secret |
| `ConnectionStrings:Redis` | `redis` |
| `Authentication:Authority` | `publicUrls.keycloak` + `realm` |
| `Authentication:MetadataAddress` | внутренний адрес Keycloak в кластере (`http://<релиз>-keycloak:8180`), сам |
| `Authentication:Audience`, `Keycloak:ClientId` | `service.audience`, `service.clientId` (`auth-api`, `auth-bff` — как у `create-project.sh`) |
| `Keycloak:ClientSecret`, `PreviousClientSecret`, `RegistrationToken` | `AUTH_BFF_CLIENT_SECRET`, `AUTH_BFF_CLIENT_SECRET_PREVIOUS`, `AUTH_REGISTRATION_TOKEN` из Secret |
| `DataProtection:CertificatePath` и пароль | файл из Secret `<релиз>-data-protection`, пароль — `AUTH_DATA_PROTECTION_CERT_PASSWORD` |
| `AllowedHosts` | `service.allowedHosts`, по умолчанию домен `publicUrls.service` и `localhost` (пробы kubelet) |
| `ForwardedHeaders:TrustedNetworks` | `service.trustedNetworks` — сеть подов, по умолчанию `10.0.0.0/8` |
| `Cookies:Secure` | `service.cookies.secure` (`Domain` нет: cookie только для хоста сервиса входа) |
| `ReturnUrls:AllowedOrigins` | `service.returnOrigins` |
| остальное | `service.extraEnv` |

Пропущено обязательное значение — `helm template` и `helm install` падают с подсказкой, что задать.

## Грабли

- **dotnet как PID 1.** Упавший при старте процесс в контейнере не завершается (ядро игнорирует `SIGABRT`
  для PID 1), контейнер висит в `running`. В `compose.yaml` стоит `init: true`; в проде нужно то же —
  `--init`, `tini` или аналог оркестратора (в чарте — общее пространство процессов пода, PID 1 у него `pause`).
- **`AllowedHosts` в проде** — проверки здоровья от оркестратора по IP пода получат 400. Для них оставлен
  `localhost`; если проверка ходит по другому имени — добавьте его.
- **Таблицы в схеме `auth`**, а не `public`: `select * from auth.<таблица>`.
