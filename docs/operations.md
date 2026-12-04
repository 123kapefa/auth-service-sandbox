# Эксплуатация: что смотреть и что делать

Документ для того, кто дежурит по сервису входа: как понять, что всё работает, что делать, когда пришло оповещение, сколько нагрузки сервис держит и что проверить
перед боем. Подробности по каждой теме — в документах, на которые стоят ссылки; здесь они собраны в порядок действий.

Что поставлено на этапе «Эксплуатация»: метрики и дашборд, единые логи и сквозная трассировка, оповещения, лимиты запросов, резервные копии с проверкой восстановления,
нагрузочный прогон, кэш каталога приложений. Всё это включается настройками и проверяется скриптами `scripts/keycloak/check-*.sh` (как повторить — [в конце](#как-повторить-проверки-этапа)).

## 1. Что измеряем

| Вопрос | Метрика (Prometheus) | Норма |
|---|---|---|
| Сервис и Keycloak живы? | `up{job="auth-service"}`, `up{job="keycloak"}` | 1 |
| База сервиса и Redis готовы? | `auth_dependency_up{dependency="database"\|"redis"}` | 1 |
| Люди входят? | `auth_logins_total{result}` (`success`, `state_lost`, `denied`, `invalid`, `exchange_rejected`, `exchange_error`), события Keycloak `keycloak_user_events_total{event="login"}` | доля неудач < 50 %; всплеск неудач — перебор или сломанный способ входа |
| Сессии держатся? | `auth_refreshes_total{result}` (`ok`, `no_session`, `rejected`, `error`) | `error` и `rejected` — единицы процентов |
| Keycloak отвечает сервису? | `auth_keycloak_requests_total{target,outcome}`, `auth_keycloak_request_duration_seconds` | `5xx` и `error` — почти ноль; p95 — десятки миллисекунд |
| Отзыв токенов работает? | `platformauth_token_checks_total{status}`, `platformauth_revocation_store_errors_total{mode,kind}` | `unavailable` и ошибки Redis — ноль |
| Коды доходят? | `platform_code_sent_total`, `platform_code_verified_total`, `platform_code_refused_total{reason}`, `platform_code_cost_kopecks_total` | введено > 60–70 % отправленных |
| Накрутка? | `platform_code_budget_alerts_total{percent}`, `auth_rate_limited_total{policy}` | бюджет 80 % — раз в сутки не чаще; 429 — единицы |
| Кэш каталога работает? | `auth_catalog_cache_total{result}` | `hit` много больше `miss` |
| События доходят до подписчиков? | `max(auth_outbox_oldest_pending_age_seconds)`, `max(auth_outbox_dead)`, `auth_webhook_deliveries_total{result}`, `auth_outbox_messages_total{result}` | возраст самого старого — секунды, «мёртвых» нет, `failed` и `retry` — единицы |
| События Keycloak (создан, удалён) подбираются? | `auth_keycloak_events_polled_total{result}` | `ok` растёт каждые 15 с, `error` нет |
| События о действиях попадают в очередь? | `auth_events_not_queued_total`, `auth_audit_write_failed_total` | не растут |
| Приглашения принимают? | `auth_invitations_total{result}` | `accepted` идёт за `created`; много `expired` — ссылки не доходят до людей или не открываются вовремя |
| Очистка по срокам идёт? | `auth_retention_deleted_total{kind}`, страница «Хранение данных» | растёт по мере устаревания данных (на малом проекте может быть 0); «последняя очистка» на странице — не старше интервала (час). Оповещения нет |
| Действия поддержки доходят до конца? | `auth_support_actions_total{action,result}`, `auth_support_notices_total{result}` | `ok` почти всегда; `partial` (сессии не завершились — повторить «Выйти везде») и `failed`/`no_email` (человек не уведомлён — сообщить самим) разбирать по каждому случаю, `error` — единицы. Оповещения нет ([support-actions.md](support-actions.md)) |
| Удаления аккаунтов доходят до конца? | `auth_account_deletions_total{result}` | `completed` идёт за `requested` через 14 дней; `error` — единицы, `blocked` разобрать. Оповещения нет |
| Выгрузки данных собираются? | `auth_data_exports_total{result}` | `error` — единицы (Keycloak или база недоступны). Оповещения нет |

Полный перечень меток и пример запросов — [monitoring.md](monitoring.md#метрики-сервиса-входа). Порты метрик (`:9100` сервис, `:9000` Keycloak) наружу не публикуются.

## 2. Как смотреть дашборд

Grafana → папка «Сервис входа» → дашборд «Сервис входа» (на стенде — http://localhost:3030; в бою — [импорт JSON](monitoring.md#в-бою)). Переменная вверху — **проект (realm)**:
она фильтрует панели Keycloak и кодов; панели сервиса общие.

Читать сверху вниз:

1. **Вход и отказы (сервис).** Верхняя строка: входов и отказов за час, доля отказов за 15 минут, не принятые refresh, сбои Keycloak, ошибки Redis. Любая красная — повод
   открыть ниже. В графиках «Возвраты со страницы входа» растущий `exchange_error` — Keycloak недоступен или отвечает ошибкой, `invalid` и `denied` — люди отменяют вход
   или приходят не по ссылке; `state_lost` — потерянная метка входа (не отказ).
2. **Keycloak: события входа.** Причины отказа: `invalid_user_credentials` — неверный пароль или код, `user_temporarily_disabled` — человека заблокировала защита от перебора,
   `expired_code` — вернулись по старой ссылке. Много `invalid_user_credentials` с одного IP — перебор.
3. **Токены, отзыв, Redis.** `unavailable` в проверках токена — Redis недоступен при режиме «закрыто»; ошибки хранилища: `connection` — Redis недоступен, `server` — отказ ACL или пароль.
4. **Коды входа.** Доля введённых за час (норма — больше 60–70 %), расход за сутки, отказы в отправке по причинам (`limit`, `captcha`, `country`, `budget`, `failed`, `method-disabled`, `no_phone`), капча недоступна.
5. **Сервис: запросы и процесс.** Коды ответов, p95 по маршрутам, память и процессор.

Сначала смотрите сколько (объём), потом доля (отказы), потом причину. Один всплеск ночью при малом объёме — не авария: правила оповещений сами молчат, пока событий мало
(пороги — в [monitoring.md](monitoring.md#оповещения)).

## 3. Пришло оповещение — что делать

Оповещения приходят письмом (пример маршрутов — [alertmanager.yml](../deploy/monitoring/alertmanager.yml)); **critical** — будить, **warning** — разобраться в рабочее время.
Подавление: пока горит `AuthServiceDown` или `AuthKeycloakDown`, оповещения-следствия (ошибки refresh, доля неудачных входов) молчат — чинить нужно первичное.

**Первые пять минут — всегда одни и те же:**

```bash
curl -s https://<сервис>/health/ready           # 200 — база и Redis на месте; 503 — не готов
docker compose ps                                # Compose; в Kubernetes — kubectl -n <ns> get pods
docker compose logs --tail 200 auth-service      # Kubernetes: kubectl logs deploy/<релиз>-service --tail 200
docker compose logs --tail 200 auth-keycloak     # Kubernetes: kubectl logs deploy/<релиз>-keycloak --tail 200
```

Имена сервисов — в поставке `deploy/compose.yaml` (команды выше выполняют из каталога, куда подключён файл, или с `-f deploy/compose.yaml`): `auth-service`, `auth-keycloak`,
`auth-db`, `auth-keycloak-db`, `auth-redis`. В песочнице (`compose.yaml` в корне репозитория) — `auth-service`, `keycloak`, `postgres`, `keycloak-postgres`, `redis`.
Готовность Keycloak (`/health/ready`) — на порту управления `:9000`, наружу он не публикуется: проверяйте изнутри (`docker compose exec`, `kubectl exec`) или по `up{job="keycloak"}`.

Человеку, у которого ошибка, — просить `traceId` из тела ответа или заголовок `X-Trace-Id`: по нему находятся записи сервиса и Keycloak
([monitoring.md](monitoring.md#логи-и-сквозная-трассировка)).

### Сервис или Keycloak не отвечает — `AuthServiceDown`, `AuthKeycloakDown`, `AuthMetricsMissing`

- Вход и админка не работают (`AuthServiceDown`) или новые входы не проходят, а вошедшие работают до 15 минут (`AuthKeycloakDown`).
- Проверьте: процесс или под перезапускается (`docker compose ps`; `kubectl describe pod` — `OOMKilled`), миграция упала (Kubernetes: `kubectl logs job/<релиз>-migrator`), база недоступна
  ([`/health/ready`](#база-сервиса-недоступна--authdatabaseunavailable)). Keycloak после старта прогревается минутами; в кластере проверьте обе реплики.
- Сделайте: исправить причину и перезапустить (`docker compose up -d auth-service` / `kubectl rollout restart deploy/<релиз>-service`). Если упало после обновления — откат
  ([migrations.md](migrations.md#порядок-развёртывания), [release.md](release.md#новая-версия)).
- `AuthMetricsMissing`: метрики не собираются, хотя сервис жив — цель убрана из `prometheus.yml`, порт метрик закрыт или `Metrics:Port=0`.

### Ошибки Keycloak у сервиса — `AuthKeycloakErrors`, `AuthRefreshKeycloakErrors`, `AuthRefreshFailures`

- Люди теряют сессию через 15 минут (токен не обновляется), вход отказывает.
- Какая цель: `sum by (target, outcome) (rate(auth_keycloak_requests_total[5m]))` — `token`, `admin`, `keys`, `logout`, `registration`, `other`. Журнал Keycloak по `traceId`.
- Чаще всего: Keycloak перегружен (смотрите процессор — [ёмкость](#4-сколько-держит-сервис)), его база (`keycloak-postgres` / `auth-keycloak-db`) недоступна или заканчивается диск,
  сменили секрет клиента и не обновили (`Keycloak__ClientSecret`).
- `AuthRefreshFailures` с `rejected` без `error`: сессии просто заканчиваются (обычно утром после выходных) — не авария, если объём обычный.

### База сервиса недоступна — `AuthDatabaseUnavailable`

- `/health/ready` отвечает 503; журнал входов, ключи сервисов и устройства недоступны. Вход (Keycloak) и проверка токенов продолжают работать.
- Проверьте: `pg_isready -h <хост>`, диск и число соединений Postgres, права и пароль (`AUTH_DB_PASSWORD`).
- База потеряна — восстановить из копии: [migrations.md](migrations.md#резервные-копии), порядок — `scripts/backup/restore.sh`.

### Redis недоступен — `AuthRedisUnavailable`, `AuthRevocationStoreErrors`, `AuthTokenChecksUnavailable`

- Мгновенный отзыв токенов не работает. Режим при сбое задан настройкой: **«открыто»** — токены пропускаются (заблокированный человек действует до 15 минут), **«закрыто»** —
  сервис отвечает 503 (`auth.revocation_unavailable`, оповещение `AuthTokenChecksUnavailable`). Режимы и выбор — [environments.md](environments.md#сбои-redis-и-капчи-открыто-или-закрыто).
- `kind=connection` — Redis недоступен или таймаут; `kind=server` — отказ ACL или пароля при «живом» Redis ([права пользователей](environments.md#redis-пользователи)).
- Сделайте: вернуть Redis. Отметки отзыва, записанные за время сбоя, могли не дойти (`platformauth_revocation_writes_total{result="error"}`): кого блокировали или выводили
  из систем в это время, повторите (`«выйти везде»`).

### Очередь событий не доставляется — `AuthOutboxStuck`, `AuthOutboxDead`, `AuthEventsNotQueued`

Сервис присылает подписчикам события о людях (блокировка, роли, доступ, создание); они лежат в очереди в базе сервиса и уходят фоном ([events.md](events.md)). Остановка очереди не ломает вход и API:
страдают только получатели событий.

**`AuthOutboxStuck`** — самое старое событие ждёт больше 10 минут.

1. Админка → «Подписки» (админ проекта): у каждой подписки — когда получатель последний раз принял событие и последний сбой с причиной. Типичные причины:
   - «Получатель ответил HTTP 401» — у получателя не тот ключ подписи (после перевыпуска ключа он не обновлён, или время на его машине сильно уходит: допуск 5 минут);
   - «Адрес запрещён политикой…» или «Адрес получателя указывает во внутреннюю сеть» — адрес `http` или во внутренней сети, а `Events:AllowHttp` / `Events:AllowPrivateAddresses` выключены ([environments.md](environments.md#события-очередь-доставки-и-приглашения));
   - «Нет соединения с получателем» или «не ответил за 10 с» — получатель недоступен, перегружен или обрабатывает событие дольше 10 секунд (принимайте быстро, работайте после ответа);
   - «Получатель ответил HTTP 5xx / 4xx» — смотрите журнал получателя; редирект (`3xx`) тоже сбой, редиректы не выполняются.
2. Если подписок нет или сбоев у них нет, а возраст растёт — доставка остановилась: журнал сервиса (`Outbox dispatch loop failed`, `Outbox message … was not delivered`), доступность базы.
3. Исправьте причину у получателя. Сообщения повторяются сами, пауза между попытками растёт от 5 с до часа (с умолчаниями на 30 попыток уходит около 20 часов), поэтому после починки доставка может занять до часа.
   Ускорить можно вручную в базе сервиса (psql к базе `auth_service`): `update auth.outbox_messages set next_attempt_at = now() where delivered_at is null and dead_at is null;`.
4. События одного человека для одной подписки идут по порядку, поэтому одно застрявшее сообщение держит и следующие этого же человека в этой подписке; остальные доставляются.

Что в очереди — запрос в базе сервиса (в `payload` данные о людях: не копируйте его наружу):

```sql
select type, count(*) as ждут, min(created_at) as самое_старое, max(attempts) as попыток, max(last_error) as последняя_ошибка
from auth.outbox_messages where delivered_at is null and dead_at is null group by type;
```

Ключ сообщения — `{id подписки без дефисов}:{id человека без дефисов}`; id подписки есть в админке и в `GET /auth/admin/subscriptions`.

**`AuthOutboxDead`** — есть «мёртвые» сообщения: исчерпаны попытки (`Outbox:MaxAttempts`, 30), больше они не отправляются. Подписчик **мог пропустить** блокировку, смену ролей или закрытие доступа.

```sql
select id, type, key, created_at, dead_at, attempts, last_error from auth.outbox_messages where dead_at is not null order by dead_at;
```

- Сначала выясните, почему получатель не принимал (причина — в `last_error` и у подписки), и почините.
- Затем **сверьте состояние получателя с сервисом входа** (люди, блокировки, роли по API с ключом сервиса): это надёжнее, чем повторять события, потому что мёртвое сообщение не задерживает следующие
  и они могли уже дойти раньше его.
- Штатной кнопки «повторить» нет. Вернуть сообщение в очередь можно вручную: `update auth.outbox_messages set dead_at = null, attempts = 0, next_attempt_at = now(), last_error = null where id = '<id>';` — но событие
  придёт позже более новых событий того же человека; обработчик получателя должен это пережить (сверяйтесь с `occurredAt`).
- «Мёртвые» удаляются через `Outbox:DeadRetentionDays` (90): разобрать нужно раньше. Оповещение гаснет, когда их не остаётся.

**`AuthEventsNotQueued`** (critical) — за 15 минут действия (блокировка, роли, доступ, смена номера) выполнены, а событие в очередь записать не удалось: база сервиса недоступна. Эти события **потеряны**,
повторить их нечем. Вернуть базу ([AuthDatabaseUnavailable](#база-сервиса-недоступна--authdatabaseunavailable)) и сверить данные получателей. Рядом растёт `auth_audit_write_failed_total` (так же не записан журнал действий).

**Получатель молчит, оповещений нет.** Проверьте по порядку: подписка включена (выключенная события не копит); типы событий и приложение подписки подходят (пустой список типов — все); событие вообще было (журнал действий в админке).
События Keycloak (создан, удалён, смена почты) приходят с задержкой опроса (`Events:KeycloakPollSeconds`, 15 с): `auth_keycloak_events_polled_total{result="ok"}` должен расти; растёт `error` — Keycloak или его Admin API недоступны для сервиса
(оповещения на это нет); `KeycloakPollSeconds=0` — опрос выключен. Всплеск больше `Events:KeycloakMaxPages` × 100 событий за окно опроса теряет самые старые ([events.md](events.md#ограничения)).

### Удаление аккаунта, очистка по срокам, выгрузка

Оповещений на эти три процесса **нет**: сервис не будит, если очистка встала или удаление застряло. Смотрите сами — раз в неделю и после обновлений. Что они делают и что удаляют — [personal-data.md](personal-data.md).

**Страница «Хранение данных»** — админка → «Хранение данных» (`/admin/retention`, право `audit.view`; API — `GET /auth/admin/retention`): по каждому виду срок, откуда он (сервис, очередь событий, Keycloak),
когда очистка последний раз сработала и сколько удалила. «Последняя очистка» и счёт хранятся в памяти реплики, поэтому после перезапуска пусто, а при нескольких репликах страница показывает ту, что ответила.

**Очистка не идёт.**

1. `auth_retention_deleted_total{kind}` не растёт неделями при том, что данным больше срока — проверьте, что очистка включена: `Retention:RunEveryMinutes` не `0` ([environments.md](environments.md#персональные-данные-сроки-хранения-удаление-аккаунта-согласие)).
   Неверные значения сервис не принимает при старте (не стартует вовсе), так что «молча сломанных» настроек нет, а `0` у вида — «не чистить».
2. В журнале сервиса: `Очистка по сроку хранения: … не вышло, следующий круг повторит` — база недоступна или тайм-аут; `круг не удался` — сбой целого круга. Сбой вида не считается «последней очисткой» — страница
   покажет старую дату.
3. Сколько накопилось: `select count(*), min(occurred_at) from auth.audit_entries;` (аналогично `auth.login_devices` — `created_at`, `auth.invitations`, `auth.account_deletion_requests`). Строк больше пачки (1000)
   очистка удаляет несколькими запросами за один круг.
4. Срок событий входа Keycloak очисткой сервиса **не управляется**: `eventsExpiration` realm, страница его показывает или пишет «не известен».

**Удаление застряло.** Запрос человека (`auth.account_deletion_requests`, статус `Pending`) с `scheduled_at` в прошлом должен исчезнуть в течение минут.

```sql
select id, user_id, requested_at, scheduled_at, status, attempts, next_attempt_at, locked_until, started_at
from auth.account_deletion_requests where status = 'Pending' and scheduled_at < now() order by scheduled_at;
```

- **`attempts` растёт, `next_attempt_at` в будущем** — обработчик берёт запрос и не справляется (Keycloak или база недоступны); пауза растёт 1, 2, 4… до часа. Смотрите журнал сервиса (`Account deletion of user … failed; will retry`,
  `postponed`) и `auth_account_deletions_total{result="error"}`; причина обычно в [Keycloak](#ошибки-keycloak-у-сервиса--authkeycloakerrors-authrefreshkeycloakerrors-authrefreshfailures) или
  [базе](#база-сервиса-недоступна--authdatabaseunavailable). После починки запрос уйдёт сам.
- **`attempts` 0, ничего не происходит** — обработчик выключен (`AccountDeletion:PollSeconds: 0`) или сервис остановлен.
- **`locked_until` в будущем, `started_at` заполнен, а пользователь ещё есть в Keycloak** — реплика упала после точки невозврата: по истечении аренды (`AccountDeletion:LeaseSeconds`, 5 минут) запрос возьмёт другая и
  дойдёт до конца; отмена в это время закрыта.
- **`postponed: another replica is deleting an admin`** в журнале — штатно: проверка «последний админ» идёт по одному на весь сервис, запрос ждёт следующего круга.
- **Статус `Blocked`** (`auth_account_deletions_total{result="blocked"}`): к сроку человек оказался единственным админом приложения (`blocked_apps` — какие). Это не сбой: человек видит «Удаление остановлено»
  в кабинете. Свяжитесь с ним или с владельцем приложения: пусть передадут права, затем человек запросит удаление снова. Остановленный запрос хранится `Retention:AccountDeletionBlockedDays` (180).
- **Токены удалённого человека** отзываются отметками в Redis; если Redis был недоступен, в журнале `Tokens of deleted user … were not revoked; they expire on their own` — токены истекут сами (до 15 минут).
- **Подписчик не получил `user.deleted`** — как любое событие: [очередь событий](#очередь-событий-не-доставляется--authoutboxstuck-authoutboxdead-autheventsnotqueued).

**Выгрузка данных не отдаётся.** 429 — человек выгрузил 5 раз за час (`RateLimiting:DataExport`; счёт в памяти реплики: после перезапуска или на другой реплике он свой). Ошибка и `auth_data_exports_total{result="error"}` — Keycloak или база
не ответили: выгрузка собирается целиком, при сбое любой части файла нет; смотрите [Keycloak](#ошибки-keycloak-у-сервиса--authkeycloakerrors-authrefreshkeycloakerrors-authrefreshfailures) по `traceId` из ответа.

**Согласие не появляется на входе.** Проверьте, что включено в админке («Согласие») и что заданы версия и ссылка: при неполных настройках согласие **тихо не запрашивается**, единственный след —
предупреждение в журнале Keycloak `Согласие включено в realm …, но настройки неполные или неверные`. Версию человека и актуальность видно в карточке («не актуально»); при недоступном плагине признак не ставится.

### Перебор и неудачные входы — `AuthLoginFailuresSpike`, `AuthLoginFailureShareHigh`

- Много неверных паролей или кодов за 5 минут (`Spike`) либо больше половины попыток неудачны (`ShareHigh`).
- Если вместе растёт и объём — перебор: найдите IP в событиях Keycloak (`LOGIN_ERROR`, поле `ipAddress`) и закройте его на прокси (пример с `limit_req` —
  [environments.md](environments.md#прокси-к-keycloak-что-пускать-наружу)). Keycloak сам блокирует человека после серии неудач (`user_temporarily_disabled`; в шаблоне проекта — пять неудач подряд, `failureFactor`).
- Если объём обычный, а отказов много — сломан способ входа: письма не доходят (почта), провайдер звонков и SMS, тема входа. Проверьте на себе: войти этим способом.

### Коды входа — `AuthCodeVerifiedShareLow`, `AuthCodeBudgetNearlyExhausted`, `AuthCodeBudgetExhausted`, `AuthCaptchaUnavailable`

- `VerifiedShareLow`: введено меньше 40 % отправленных. Смотрите отказы по причинам `platform_code_refused_total{reason}` и расход: коды не доходят (провайдер) либо идёт накрутка отправок.
- `BudgetNearlyExhausted` (80 %) — необычный расход: накрутка; `BudgetExhausted` (100 %) — SMS с кодами выключены до полуночи по времени проекта (звонки, коды на почту и вход по паролю работают).
  Что сделать: разобраться с расходом; если это настоящий рост, поднять дневной бюджет (настройки проекта: [login-methods.md](login-methods.md#что-настраивает-администратор-проекта)).
  Письма по бюджету приходят один раз (без «RESOLVED»): состояние держится до полуночи.
- `AuthCaptchaUnavailable`: SmartCaptcha не отвечает; поведение — `captcha-on-outage` (`pass` — капча считается пройденной, лимиты действуют; `reject`).

### Усиление входа: письма о новом устройстве, проверка паролей

Оповещений нет: смотрите метрики запросом, ориентируйтесь на жалобы людей. Описание — [login-hardening.md](login-hardening.md).

- **Письма о входе с нового устройства.** `sum by (result) (increase(auth_new_device_notices_total[1d]))`. Много `failed` — не работает письмо (почта Keycloak, тема писем) или Keycloak недоступен для сервиса: в журнале сервиса `New device notice … failed`/`was not sent`, без адресов.
  Много `no_channel` — у людей нет подтверждённой почты, а SMS не уходят (бюджет исчерпан, нет провайдера). `throttled` — человек получил сверх `Notifications:NewDeviceMaxPerDay`: частые входы с новых устройств (или перебор). Письмо без ссылки на «Устройства» — не задан `Notifications:PublicBaseUrl`, а адрес запроса не входит в `ReturnUrls:AllowedOrigins`.
- **Проверка паролей по утечкам.** `sum by (realm, result) (increase(platform_pwned_checks_total[1h]))`. Растёт `error` — сервис проверки недоступен (сеть Keycloak до `api.pwnedpasswords.com`, лимит, блокировка), пароли принимаются без проверки; в журнале Keycloak — WARN с кодом причины
  (`timeout`, `http_429`, `http_5xx`, `http_4xx`, `redirect`, `bad_response`, `io_error`) раз в минуту. Закрытая сеть — выключите проверку словом `off` в `AUTH_PWNED_API_URL`. Строки `Проверка паролей по базам утечек: выключена` или `ВЫКЛЮЧЕНА` в журнале Keycloak при старте — адрес `off` или опечатка.
  Не ставится и не меняется пароль при живом сервисе проверки — политика не разбирается (откат образа без плагина): `scripts/project/remove-pwned-policy.py <проект>`.
- **Второй фактор у админов.** Человек не может войти — смотрите его фактор в карточке («Второй фактор», «обязателен по роли»); если заперты все, аварийный выход — [login-hardening.md](login-hardening.md#второй-фактор-для-администраторов). Включение записано в журнале (`ProjectSecondFactorChanged`).
- **Привязка внешнего входа.** Жалобы «код не приходит» — те же причины, что у входа по коду (`platform_code_refused_total`, бюджет); блокировка по аккаунту после серии неверных кодов держится и в новой сессии входа.
- **Step-up.** 401 `auth.step_up_required` — не сбой, а штатный запрос подтверждения; растёт, если срок `StepUp:RecentMinutes` у приложения слишком мал или клиент не отправляет человека на повторный вход.

### Мониторинг сам не работает — `Watchdog`, `AuthDependencyChecksStale`

- Пропал сигнал `Watchdog` у внешнего «сторожа»: упал Prometheus, Alertmanager или канал до получателя — остальные оповещения молчат. Проверьте их процессы и адрес сторожа
  ([monitoring.md](monitoring.md#оповещения)).
- `AuthDependencyChecksStale`: проверки готовности базы и Redis не выполняются (`auth_dependency_up` показывает старое значение). Перезапустите сервис, смотрите журнал.

### Нет оповещения, но люди жалуются на 429

Лимиты запросов (`/auth/login`, `/auth/refresh`, `/auth/invite/*`, `/auth/services/*`, выгрузка данных, запрос и отмена удаления аккаунта) отвечают 429 с `Retry-After`; оповещения на них нет, цифры — `sum by (policy) (rate(auth_rate_limited_total[5m]))`.
Если 429 получают настоящие клиенты — за прокси все видны одним адресом (не настроен `ForwardedHeaders:TrustedNetworks`) или лимит мал для вашего NAT.
[environments.md](environments.md#лимиты-на-запросы-к-сервису).

## 4. Сколько держит сервис

Измерено на одной машине (8 ядер, k6 на ней же), полные таблицы и методика — [load-testing.md](load-testing.md):

| Операция | Держит | Что упирается |
|---|---|---|
| Вход (страница, пароль, callback) | около 160 в секунду на одном Keycloak; около 120 в кластере из двух реплик на той же машине | процессор Keycloak: ≈ 34 мс на вход |
| Обновление токена | не меньше 1000 в секунду | Keycloak, ≈ 1.1 мс |
| Проверка токена и отзыва | не меньше 2400 в секунду | сервис, ≈ 0.15 мс |
| API для сервисов (проверка доступа) | не меньше 1800 в секунду после кэша каталога (до него — 590) | Keycloak (3 обращения на запрос) |

**Планирование:** ядра Keycloak считают по пику входов в секунду (около 4 ядер на каждые 100) и держат запас; сервис, Redis и базы не узкое место. При росте — реплики Keycloak
со своими ядрами. Свои цифры на своём железе: `scripts/load/bench.sh login "20 40 80 160" 25s` ([load-testing.md](load-testing.md#как-запустить)).

**Чего не знаем:** долгие прогоны (часы), отдельная машина для генератора, TLS и прокси, вход по коду на телефон под нагрузкой — [load-testing.md](load-testing.md#что-не-проверено).

## 5. Копии и восстановление

- Копии обеих баз по расписанию (раз в сутки в 03:00 по умолчанию), срок 14 дней, не меньше трёх последних — `docker compose --profile backup up -d` (Compose) или `backup.enabled` (Helm).
  Пара файлов с общей меткой времени: копия Keycloak восстанавливается только вместе с копией сервиса.
- **Допустимая потеря данных** — до суток по умолчанию (между копиями); чаще — расписанием или средствами Postgres. Redis не копируется.
- **Копии вне машины — обязательны**: том рядом с базами не спасает от потери диска. Копии содержат персональные данные: шифруйте и ограничьте доступ.
- Восстановление: `scripts/backup/restore.sh --dir <каталог> --deploy|--stand --yes` (Compose), шаги для Kubernetes — [migrations.md](migrations.md#резервные-копии).
  **Оно стирает текущее содержимое обеих баз** и заменяет его копией (всё записанное после копии пропадает): если оно ещё нужно, сначала снимите копию текущего состояния. Сбой посередине оставляет
  сервисы остановленными, а базы пустыми или заменёнными частично; скрипт говорит, что делать (повторить с той же меткой). Расписание — по времени контейнера (UTC). Базы снимаются одна за другой,
  не в один момент: после восстановления проверьте список ключей сервисов в админке.
- Проверка, что копии годятся: `scripts/keycloak/check-backup.sh` (копия, потеря баз, восстановление, `check-stand`); раз в месяц — workflow «Проверка копий». Перед обновлением версии
  с миграциями — свежая копия (`last-success`).

## 6. Перед боем

- [ ] Секреты в хранилище, не в файлах ([secrets.md](secrets.md)); сертификат DataProtection; пароли баз и Redis.
- [ ] Прокси с https, наружу только `/realms/<проект>` и `/resources` (`check-public-paths.sh`); `ForwardedHeaders:TrustedNetworks` — только свой прокси.
- [ ] Redis с пользователями (ACL), включая права на канал `auth:catalog:changed` ([пример](../deploy/redis/redis.conf.example)).
- [ ] Prometheus собирает `auth-service:9100` и `auth-keycloak:9000`; дашборд импортирован; правила оповещений подключены; **получатели и внешний «сторож» Watchdog настроены**
  ([alertmanager.yml](../deploy/monitoring/alertmanager.yml) — пример, адреса ваши); порт Alertmanager наружу не открыт.
- [ ] Коллектор OpenTelemetry (если нужны трассы) вырезает данные людей; журналы собираются; срок хранения журналов как у персональных данных.
- [ ] Копии включены и вынесены с машины; проверка восстановления прошла у вас.
- [ ] События: подписки получателей созданы по https (`Events:AllowHttp` и `Events:AllowPrivateAddresses` в бою выключены, если не нужны), ключи подписи — в хранилище секретов получателей; получатели отвечают быстро
  и безопасны к повтору; кто разбирает `AuthOutboxDead` и `AuthEventsNotQueued`, назначен ([events.md](events.md)).
- [ ] Лимиты запросов подобраны под нагрузку и NAT ваших клиентов; сервисы-потребители понимают 429 (`Retry-After`).
- [ ] Режимы при сбое выбраны осознанно: Redis «открыто» или «закрыто», SmartCaptcha `pass` или `reject`; дневной бюджет на коды задан.
- [ ] Усиление входа ([login-hardening.md](login-hardening.md#чек-лист-включаем-в-боевом-проекте)): `AUTH_PWNED_API_URL` (адрес или `off` для закрытой сети) и `AUTH_PUBLIC_BASE_URL` заданы; у админов настроен второй фактор, прежде чем включать требование; оповещений на эти метрики нет — кто смотрит `auth_new_device_notices_total` и `platform_pwned_checks_total`, назначен.
- [ ] Нагрузка на вашем железе измерена (`bench.sh`), ядра Keycloak посчитаны по пику.
- [ ] Каждое оповещение хотя бы раз проверено: остановите Redis на стенде и убедитесь, что письмо пришло (`scripts/keycloak/check-alerts.sh` делает это за вас на стенде).

## 7. После выката и обновления

- Сделана свежая копия обеих баз (до выката).
- `/health/ready` сервиса и Keycloak — 200; мигратор базы и мигратор настроек проектов отработали ([migrations.md](migrations.md)).
- Дашборд: входы идут, доля отказов обычная, `exchange_error` нет; в оповещениях ничего нового.
- Кэш каталога: сразу после выката `miss` растёт, через полминуты `hit` преобладает. Изменение роли в админке видно сразу; изменение в обход сервиса (консоль Keycloak) — через 30 секунд.

## Как повторить проверки этапа

Всё, что поставлено на этапе, проверяется скриптами; новому человеку — по порядку:

```bash
cp .env.example .env && docker compose up -d --build --wait           # стенд песочницы
scripts/keycloak/registration-token.sh --write-env                    # разрешение на ключи сервисов
scripts/keycloak/check-stand.sh                                       # основа: вход, роли, права
```

| Что | Скрипт | Документ |
|---|---|---|
| метрики сервиса и Keycloak, дашборд | `check-metrics.sh` | [monitoring.md](monitoring.md) |
| логи, идентификатор трассы, трассы без секретов | `check-tracing.sh` | [monitoring.md](monitoring.md#логи-и-сквозная-трассировка) |
| оповещения: правила, письма, живые сбои | `check-alerts.sh` | [monitoring.md](monitoring.md#оповещения) |
| лимиты запросов (429) | `check-rate-limits.sh` | [environments.md](environments.md#лимиты-на-запросы-к-сервису) |
| копия, потеря баз, восстановление | `check-backup.sh` | [migrations.md](migrations.md#резервные-копии) |
| нагрузка (дымок; предел — `scripts/load/bench.sh`) | `check-load.sh` | [load-testing.md](load-testing.md) |
| кэш каталога приложений | `check-catalog-cache.sh` | [ADR 0021](tech/adr/0021-app-catalog-cache.md) |
| события: подписки, подпись, повторы, события Keycloak | `check-events.sh` | [events.md](events.md) |
| приглашения сотрудников | `check-invitations.sh` | [access-and-roles.md](access-and-roles.md#приглашения-сотрудников) |
| смена номера и отвязка внешнего входа за человека, ключи доступа в карточке | `check-support-actions.sh`, `check-admin.sh` | [support-actions.md](support-actions.md) |
| согласие на обработку: настройки, экран, запись, новая версия, отказ | `check-consent.sh` | [personal-data.md](personal-data.md#согласие-на-обработку) |
| удаление аккаунта: запрос, отмена, срок, `user.deleted`, последний админ | `check-account-deletion.sh` | [personal-data.md](personal-data.md#удаление-аккаунта) |
| второй фактор для администраторов | `check-admin-second-factor.sh` | [login-hardening.md](login-hardening.md#второй-фактор-для-администраторов) |
| письмо о входе с нового устройства | `check-new-device.sh` | [login-hardening.md](login-hardening.md#письмо-о-входе-с-нового-устройства) |
| проверка паролей по утечкам (заглушка `pwned-stub`) | `check-pwned-password.sh` | [login-hardening.md](login-hardening.md#проверка-паролей-по-базам-утечек) |
| привязка внешнего входа кодом | `check-link-by-code.sh` | [login-hardening.md](login-hardening.md#привязка-внешнего-входа-кодом) |
| step-up на примере магазина | `check-step-up.sh` | [login-hardening.md](login-hardening.md#подтверждение-действия-приложения-step-up) |
| сроки хранения и очистка | `check-retention.sh` | [personal-data.md](personal-data.md#сколько-хранится) |
| описание API совпадает с кодом (в CI на каждый PR) | `scripts/ci/check-openapi.sh` | [embedding-guide.md](embedding-guide.md#9-события-клиент-для-браузера-описание-api) |
| существующий проект на сервисе входа (education-platform; вручную) | `check-education-platform.sh` | [embedding-guide.md](embedding-guide.md#пример-education-platform) |
| счётчики кодов в кластере, кэш на двух репликах | `scripts/k8s/check-kind.sh` | [kubernetes.md](kubernetes.md#стенд-в-kind) |
| развёртывание из образов | `check-deploy.sh` | [release.md](release.md) |

В CI это тяжёлые проверки: ночью, на тег, вручную и на PR по метке `run-heavy` (три параллельных стенда, развёртывание, kind, копии); лёгкий CI идёт на каждый PR
([README](../README.md#живые-проверки-стенда)). Решения этапа — [ADR 0016–0023](tech/adr/README.md); события, формат ошибок и приглашения — [ADR 0024–0026](tech/adr/README.md); согласие, права человека на свои данные и сроки хранения — [ADR 0027–0029](tech/adr/README.md); действия поддержки за человека — [ADR 0030](tech/adr/0030-support-actions.md).
