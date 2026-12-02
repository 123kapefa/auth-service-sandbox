#!/usr/bin/env bash
# Проверка 15.4: сроки хранения данных сервиса и фоновая очистка. В базу сервиса вставляются устаревшие строки каждого вида (журнал действий, устройства входа,
# приглашения в конечных статусах, запросы на удаление аккаунта) рядом со свежими, ожидающими и теми, чей срок ещё не вышел; на стенде очистка запускается
# раз в 5 с (Retention__RunEverySeconds, AUTH_RETENTION_RUN_EVERY_SECONDS в compose.yaml; в бою — раз в час, Retention__RunEveryMinutes). Проверяется: устаревшее
# удалено, свежее и ожидающее осталось, GET /auth/admin/retention отдаёт таблицу (сроки сервиса, очередь событий и Keycloak) и результат очистки, счётчик
# auth_retention_deleted_total{kind} вырос, очистка не пишет в журнал действий и не оставляет следов в логах, чужим таблица недоступна.
# Запуск: стенд поднят (Docker: сервис :8080, Keycloak :8180, postgres в compose), затем
#   scripts/keycloak/check-retention.sh
# Вставленные строки помечены (client_id, object_type, session_id и т. п. начинаются с retention-check) и убираются в конце, даже если проверка упала.
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"

METRICS="${METRICS:-http://127.0.0.1:${AUTH_METRICS_PORT:-9100}}"
MARK=retention-check
dc() { docker compose --project-directory "$ROOT" "$@"; }

require_service
RUNNING=$(dc ps --status running --services 2> /dev/null || true) # в переменную: grep -q при pipefail обрывает конвейер
echo "$RUNNING" | grep -qx postgres || { echo "нужен доступ к базе сервиса (docker compose, postgres): устаревшие строки вставляются в неё"; exit 1; }

# sql <запрос> — выполняет в базе сервиса; печатает первое значение
sql() { dc exec -T postgres sh -c 'psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -tAc "$0"' "$1" 2> /dev/null | head -n1 | tr -d '[:space:]'; }
# sql_script — выполняет скрипт со стандартного ввода (несколько запросов), останавливается на первой ошибке
sql_script() { dc exec -T postgres sh -c 'psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -q -v ON_ERROR_STOP=1' 2>&1; }

# api <jar> <путь> — печатает «<код> <код ошибки или ok>»; ответ — в $WORK/r.json
api() {
  curl -s -o "$WORK/r.json" -w '%{http_code}' -b "$1" -X GET "$API$2"
  printf ' '
  python3 -c '
import json,sys
try: d=json.load(open(sys.argv[1]))
except Exception: print("—"); sys.exit()
print(d["error"]["messages"][0]["code"] if d.get("error") else "ok")' "$WORK/r.json"
}
field() { python3 -c "import json,sys; r=json.load(open('$WORK/r.json'))['result']; print($1)"; }
# rule <kind> <python-выражение над правилом r> — значение из строки таблицы политики в последнем ответе
rule() { field "[x for x in r['rules'] if x['kind'] == '$1'][0]$2"; }
# metric <kind> — значение счётчика удалённого (0, если ряда ещё нет)
metric() { curl -s "$METRICS/metrics" | awk -v k="$1" '$0 ~ "^auth_retention_deleted_total\\{kind=\"" k "\"\\}" { print int($2); found = 1 } END { if (!found) print 0 }'; }
# wait_until <секунды> <команда…> — ждёт, пока команда вернёт 0
wait_until() {
  local seconds=$1 i; shift
  for ((i = 0; i < seconds; i++)); do
    "$@" && return 0
    sleep 1
  done
  return 1
}
count_audit() { sql "select count(*) from auth.audit_entries where object_type = '$MARK'"; }
count_devices() { sql "select count(*) from auth.login_devices where session_id like '$MARK-%'"; }
count_invitations() { sql "select count(*) from auth.invitations where client_id = '$MARK'"; }
count_deletions() { sql "select count(*) from auth.account_deletion_requests where blocked_apps = '{$MARK}'"; }
stale_gone() { [ "$(count_audit)" = 2 ] && [ "$(count_devices)" = 1 ] && [ "$(count_invitations)" = 3 ] && [ "$(count_deletions)" = 3 ]; }

cleanup() {
  sql_script > /dev/null << SQL
delete from auth.audit_entries where object_type = '$MARK';
delete from auth.login_devices where session_id like '$MARK-%';
delete from auth.invitations where client_id = '$MARK';
delete from auth.account_deletion_requests where blocked_apps = '{$MARK}';
SQL
}
trap 'cleanup; rm -rf "$WORK"' EXIT

ADMIN="$WORK/admin"; : > "$ADMIN"
CUSTOMER="$WORK/customer"; : > "$CUSTOMER"
login "$ADMIN" /admin/ 1234567890 > /dev/null
login "$CUSTOMER" /me/ 79990000001 > /dev/null

echo "1. Таблица политики: сроки сервиса, очереди событий и Keycloak"
check "таблица открывается админу проекта" "$(api "$ADMIN" /auth/admin/retention)" "200 ok"
check "очистка включена, на стенде — раз в несколько секунд" "$(field 'r["cleanupEnabled"], 0 < r["runEverySeconds"] <= 60')" "True True"
check "виды данных по порядку" \
  "$(field "','.join(x['kind'] for x in r['rules'])")" "audit,login_devices,invitations,account_deletions,outbox_delivered,outbox_dead,processed_events,keycloak_events"
check "сроки по умолчанию: журнал 365, устройства 180, приглашения 90, запросы на удаление 90" \
  "$(field "[x['days'] for x in r['rules']][:4]")" "[365, 180, 90, 90]"
check "очередь событий: доставленные 7, недоставленные 90, принятые события 30" "$(field "[x['days'] for x in r['rules']][4:7]")" "[7, 90, 30]"
check "откуда срок: сервис, очередь событий, Keycloak" "$(field "sorted(set(x['source'] for x in r['rules']))")" "['keycloak', 'outbox', 'service']"
check "срок событий входа — из realm Keycloak (песочница: 30 дней)" "$(rule keycloak_events "['days']")" 30
check "у каждого вида есть название и описание" "$(field "all(x['title'] and x['description'] for x in r['rules'])")" True

echo "2. Устаревшее и свежее вставлено в базу"
BEFORE_AUDIT=$(metric audit); BEFORE_DEVICES=$(metric login_devices); BEFORE_INVITATIONS=$(metric invitations); BEFORE_DELETIONS=$(metric account_deletions)
INSERTED=$(sql_script << SQL
-- журнал действий: 3 старше года, 2 моложе (в том числе 364 дня — граница ещё не пройдена)
insert into auth.audit_entries (id, occurred_at, action, object_type, object_id, changes)
select gen_random_uuid(), now() - (d || ' days')::interval, 'retention.check', '$MARK', gen_random_uuid(), '{}'
from unnest(array[400, 500, 1000, 364, 10]) as d;

-- устройства входа: 2 старше 180 дней, 1 свежее
insert into auth.login_devices (session_id, user_id, user_agent, created_at)
select '$MARK-' || d, gen_random_uuid(), 'Retention check', now() - (d || ' days')::interval from unnest(array[181, 400, 1]) as d;

-- приглашения: в конечных статусах давно (принято, отозвано, просрочено с записью статуса, просрочено без записи) — 4; остаются: принято недавно (при давнем создании),
-- ожидает со ссылкой, которая ещё действует, ожидает давно созданное, но ссылка действует
insert into auth.invitations (id, client_id, roles, channel, address, token_hash, created_at, expires_at, status, accepted_at, revoked_at)
values
  (gen_random_uuid(), '$MARK', '{operator}', 'Email', 'accepted-old@retention-check.test', md5(random()::text) || md5(random()::text), now() - interval '110 days', now() - interval '103 days', 'Accepted', now() - interval '100 days', null),
  (gen_random_uuid(), '$MARK', '{operator}', 'Email', 'revoked-old@retention-check.test', md5(random()::text) || md5(random()::text), now() - interval '110 days', now() - interval '103 days', 'Revoked', null, now() - interval '95 days'),
  (gen_random_uuid(), '$MARK', '{operator}', 'Email', 'expired-old@retention-check.test', md5(random()::text) || md5(random()::text), now() - interval '110 days', now() - interval '100 days', 'Expired', null, null),
  (gen_random_uuid(), '$MARK', '{operator}', 'Email', 'forgotten-old@retention-check.test', md5(random()::text) || md5(random()::text), now() - interval '110 days', now() - interval '100 days', 'Pending', null, null),
  (gen_random_uuid(), '$MARK', '{operator}', 'Email', 'accepted-fresh@retention-check.test', md5(random()::text) || md5(random()::text), now() - interval '110 days', now() + interval '300 days', 'Accepted', now() - interval '5 days', null),
  (gen_random_uuid(), '$MARK', '{operator}', 'Email', 'pending-fresh@retention-check.test', md5(random()::text) || md5(random()::text), now(), now() + interval '7 days', 'Pending', null, null),
  (gen_random_uuid(), '$MARK', '{operator}', 'Email', 'pending-valid@retention-check.test', md5(random()::text) || md5(random()::text), now() - interval '110 days', now() + interval '300 days', 'Pending', null, null);

-- запросы на удаление аккаунта (blocked_apps помечает наши строки): завершён и отменён давно, остановлен давно (больше 180 дней) — 3 на удаление;
-- остаются: завершён недавно, остановлен 120 дней назад (остановленные хранятся дольше), ожидающий (срок в будущем — обработчик удаления его не трогает)
insert into auth.account_deletion_requests (id, user_id, requested_at, scheduled_at, status, finished_at, blocked_apps, attempts)
values
  (gen_random_uuid(), gen_random_uuid(), now() - interval '120 days', now() - interval '106 days', 'Completed', now() - interval '100 days', '{$MARK}', 1),
  (gen_random_uuid(), gen_random_uuid(), now() - interval '120 days', now() - interval '106 days', 'Cancelled', now() - interval '100 days', '{$MARK}', 0),
  (gen_random_uuid(), gen_random_uuid(), now() - interval '250 days', now() - interval '236 days', 'Blocked', now() - interval '200 days', '{$MARK}', 1),
  (gen_random_uuid(), gen_random_uuid(), now() - interval '20 days', now() - interval '6 days', 'Completed', now() - interval '10 days', '{$MARK}', 1),
  (gen_random_uuid(), gen_random_uuid(), now() - interval '140 days', now() - interval '126 days', 'Blocked', now() - interval '120 days', '{$MARK}', 1),
  (gen_random_uuid(), gen_random_uuid(), now() - interval '400 days', now() + interval '30 days', 'Pending', null, '{$MARK}', 0);
SQL
)
check "строки вставлены без ошибок" "$INSERTED" ""
# До очистки: 5 + 3 + 7 + 6 строк (если очистка уже успела — проверка ниже всё равно увидит итог).

echo "3. Очистка удаляет устаревшее (до ~1 мин)"
check "устаревшее удалено, остальное осталось" "$(wait_until 90 stale_gone && echo да)" да
check "журнал действий: остались две моложе срока" "$(count_audit)" 2
check "устройства входа: осталось свежее" "$(sql "select session_id from auth.login_devices where session_id like '$MARK-%'")" "$MARK-1"
check "приглашения: остались принятое недавно и два ожидающих" \
  "$(sql "select string_agg(status, ',' order by status) from auth.invitations where client_id = '$MARK'")" "Accepted,Pending,Pending"
check "запросы на удаление: остались завершённый недавно, остановленный 120 дней назад и ожидающий" \
  "$(sql "select string_agg(status, ',' order by status) from auth.account_deletion_requests where blocked_apps = '{$MARK}'")" "Blocked,Completed,Pending"
check "ожидающий запрос на удаление не тронут и не выполнен" "$(sql "select attempts from auth.account_deletion_requests where blocked_apps = '{$MARK}' and status = 'Pending'")" 0

echo "4. Результат виден в таблице и в метрике"
check "таблица после очистки" "$(api "$ADMIN" /auth/admin/retention)" "200 ok"
check "журнал: очистка была, удалено не меньше 3 с запуска" "$(field "r['rules'][0]['lastRunAt'] is not None and r['rules'][0]['totalDeleted'] >= 3")" True
check "устройства: удалено не меньше 2" "$(rule login_devices "['totalDeleted'] >= 2")" True
check "приглашения: удалено не меньше 4" "$(rule invitations "['totalDeleted'] >= 4")" True
check "запросы на удаление: удалено не меньше 3" "$(rule account_deletions "['totalDeleted'] >= 3")" True
check "очередь событий и Keycloak: сервис ими не чистит — «последней очистки» нет" "$(field "all(x['lastRunAt'] is None for x in r['rules'][4:])")" True
check "метрика audit выросла не меньше чем на 3" "$(( $(metric audit) - BEFORE_AUDIT >= 3 ? 1 : 0 ))" 1
check "метрика login_devices выросла не меньше чем на 2" "$(( $(metric login_devices) - BEFORE_DEVICES >= 2 ? 1 : 0 ))" 1
check "метрика invitations выросла не меньше чем на 4" "$(( $(metric invitations) - BEFORE_INVITATIONS >= 4 ? 1 : 0 ))" 1
check "метрика account_deletions выросла не меньше чем на 3" "$(( $(metric account_deletions) - BEFORE_DELETIONS >= 3 ? 1 : 0 ))" 1
check "в метках метрики только виды данных" \
  "$(curl -s "$METRICS/metrics" | grep '^auth_retention_deleted_total' | sed 's/.*kind="\([a-z_]*\)".*/\1/' | sort | tr '\n' ' ')" "account_deletions audit invitations login_devices "

echo "5. Очистка не пишет в журнал и не оставляет следов в логах"
check "в журнале действий нет записей об очистке" "$(sql "select count(*) from auth.audit_entries where object_type <> '$MARK' and (action ilike '%retention%' or action ilike '%purge%')")" 0
LOGS=$(dc logs --no-color auth-service 2> /dev/null)
# журнал сервиса — JSON, кириллица в нём экранирована: ищем по полям записи (Kind), а не по тексту
logged() { echo "$LOGS" | grep -c "\"Kind\":\"$1\"" | awk '{ print ($1 > 0) ? "да" : "нет" }'; }
check "в журнале сервиса есть строки об очистке по видам" "$(logged audit) $(logged login_devices) $(logged invitations) $(logged account_deletions)" "да да да да"
check "в журнале сервиса нет наших адресов и сессий" "$(echo "$LOGS" | grep -c -e 'retention-check')" 0

echo "6. Доступ"
check "покупателю таблица закрыта — 403" "$(status "$CUSTOMER" GET /auth/admin/retention)" 403
check "без входа — 401" "$(curl -s -o /dev/null -w '%{http_code}' "$API/auth/admin/retention")" 401

summary
