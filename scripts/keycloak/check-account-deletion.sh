#!/usr/bin/env bash
# Проверка 15.3: человек сам удаляет аккаунт. Запрос из кабинета (/me/account-deletion): подтверждение, срок 14 дней, аккаунт пока работает, состояние
# видно в кабинете и в карточке админки, отмена и повторный запрос; единственному админу приложения — отказ account_deletion.last_admin. Когда срок
# вышел (сдвигается в базе сервиса: ждать 14 дней нельзя), фоновый обработчик удаляет пользователя в Keycloak, подписчик (webhook-receiver.py) получает
# user.deleted ровно один раз (опрос журнала Keycloak потом видит то же удаление, но второго события нет), журнал — запись об удалении только с id,
# без телефона и почты. Если за срок человек стал единственным админом — не удаляется, запрос «остановлен» и виден в кабинете.
# Приёмник — scripts/keycloak/webhook-receiver.py на этой машине (сервис в Docker ходит к нему по host.docker.internal), как в check-events.sh.
# Запуск: стенд поднят (Docker: сервис :8080, Keycloak :8180, фоновое удаление раз в 5 с — AUTH_ACCOUNT_DELETION_POLL_SECONDS в compose.yaml), затем
#   scripts/keycloak/check-account-deletion.sh
# Люди — свои пользователи песочницы вне основных (номера PERSON и SECOND, пароль $PASSWORD): скрипт заводит и удаляет их сам. Единственный админ
# приложения manager-1c — пользователь песочницы 79990000007 (его роль в проверке временно снимается и возвращается).
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"

KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
METRICS="${METRICS:-http://127.0.0.1:${AUTH_METRICS_PORT:-9100}}"
REALM=sandbox
PORT="${RECEIVER_PORT:-18101}"
PERSON="${PERSON:-79990009151}"
SECOND="${SECOND:-79990009152}"
SOLE_ADMIN=79990000007
APP=manager-1c
EVENTS="$WORK/events.jsonl"
FAILS="$WORK/fail-first"
dc() { docker compose --project-directory "$ROOT" "$@"; }

require_service
command -v python3 > /dev/null || { echo "нужен python3"; exit 1; }
RUNNING=$(dc ps --status running --services 2> /dev/null || true) # в переменную: grep -q при pipefail обрывает конвейер
echo "$RUNNING" | grep -qx postgres || { echo "нужен доступ к базе сервиса (docker compose, postgres): срок запроса сдвигается в ней"; exit 1; }

# Тела запросов — в переменных одинарными кавычками: JSON с кавычками внутри "$(...)" в bash 3.2 (macOS) ломает аргументы (brace-expansion).
CONFIRM='{"confirmed":true}'
NOT_CONFIRMED='{"confirmed":false}'
EMPTY_BODY='{}'
ROLES_ADMIN='{"roles":["admin"]}'
ROLES_NONE='{"roles":[]}'
SUBSCRIPTION_TYPES='"eventTypes":["user.deleted"]'


admin_api() { curl -s -H "Authorization: Bearer $(master_token < /dev/null)" -H 'Content-Type: application/json' "$@"; }
user_id() { admin_api "$KC/admin/realms/$REALM/users?username=$1&exact=true" | python3 -c 'import json,sys; u=json.load(sys.stdin); print(u[0]["id"] if u else "")'; }
remove_user() { local id; id=$(user_id "$1"); [ -z "$id" ] || admin_api -X DELETE "$KC/admin/realms/$REALM/users/$id" > /dev/null; }
# create_user <логин> — покупатель с паролем; номер — логин и атрибут phone
create_user() {
  python3 -c 'import json,sys
print(json.dumps({"username": sys.argv[1], "enabled": True, "attributes": {"phone": ["+" + sys.argv[1]], "active_mode": ["customer"]},
  "credentials": [{"type": "password", "value": sys.argv[2], "temporary": False}]}))' "$1" "$PASSWORD" |
    admin_api -o /dev/null -w '%{http_code}' -d @- "$KC/admin/realms/$REALM/users"
}
# sql <запрос> — выполняет в базе сервиса; печатает первое значение
sql() { dc exec -T postgres sh -c 'psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -tAc "$0"' "$1" 2> /dev/null | head -n1 | tr -d '[:space:]'; }
# due <id пользователя> — сдвинуть срок ожидающего запроса в прошлое (ждать 14 дней нельзя)
due() {
  local out; out=$(sql "update auth.account_deletion_requests set scheduled_at = now() - interval '1 minute' where user_id = '$1' and status = 'Pending' returning 1")
  [[ "$out" == UPDATE* ]] && out="" # «UPDATE0» — ни одной строки
  echo "$out"
}
# admin_login — свежий вход админа проекта (новый jar, без SSO): выдача и снятие ролей с управлением ролями требуют входа не старше 5 минут
admin_login() { : > "$ADMIN"; login "$ADMIN" /admin/ 1234567890 > /dev/null; }

# api <jar> <метод> <путь> [тело] — печатает «<код> <код ошибки или ok>»; ответ — в $WORK/r.json
api() {
  local jar=$1 args
  args=(-s -o "$WORK/r.json" -w '%{http_code}' -b "$jar" -X "$2" -H 'Content-Type: application/json')
  [ -n "${4:-}" ] && args+=(--data-raw "$4")
  curl "${args[@]}" "$API$3"
  printf ' '
  python3 -c '
import json,sys
try: d=json.load(open(sys.argv[1]))
except Exception: print("—"); sys.exit()
print(d["error"]["messages"][0]["code"] if d.get("error") else "ok")' "$WORK/r.json"
}
field() { python3 -c "import json,sys; r=json.load(open('$WORK/r.json'))['result']; print($1)"; }
# state <jar> — состояние удаления в кабинете: «статус дата-или-—»
state() {
  api "$1" GET /me/account-deletion > /dev/null
  python3 -c "import json; r=json.load(open('$WORK/r.json'))['result']; print(r['status'], r['scheduledAt'] or '—')"
}
status_of() { state "$1" | cut -d' ' -f1; }

# ev <python-выражение над списком принятых событий accepted> — значение
ev() {
  python3 -c '
import json,sys
e=[json.loads(l) for l in open(sys.argv[1]) if l.strip()]
accepted=[x for x in e if not x.get("failed")]
print(eval(sys.argv[2]))' "$EVENTS" "$1" 2> /dev/null
}
# wait_until <секунды> <команда…> — ждёт, пока команда вернёт 0
wait_until() {
  local seconds=$1 i; shift
  for ((i = 0; i < seconds; i++)); do
    "$@" && return 0
    sleep 1
  done
  return 1
}
gone() { [ -z "$(user_id "$1")" ]; }
got_deleted() { [ "$(ev 'any(x["type"]=="user.deleted" and x["body"]["userId"]=="'"$PID"'" for x in accepted)')" = True ]; }
second_blocked() { [ "$(status_of "$JAR2")" = blocked ]; }

ADMIN="$WORK/admin"; : > "$ADMIN"
JAR="$WORK/person"; : > "$JAR"
JAR2="$WORK/second"; : > "$JAR2"
JAR_SOLE="$WORK/sole"; : > "$JAR_SOLE"
RECEIVER_PID="" SUB_ID="" PID="" PID2="" SOLE_ID="" SOLE_ROLES_TAKEN=""
cleanup() {
  [ -n "$RECEIVER_PID" ] && kill "$RECEIVER_PID" 2> /dev/null
  # Роль единственного админа manager-1c возвращаем, что бы ни случилось в проверке.
  [ -n "$SOLE_ROLES_TAKEN" ] && admin_login && api "$ADMIN" PUT "/auth/admin/apps/$APP/users/$SOLE_ID/roles" "$ROLES_ADMIN" > /dev/null
  [ -n "$SUB_ID" ] && api "$ADMIN" DELETE "/auth/admin/subscriptions/$SUB_ID" > /dev/null
  [ -n "$PID" ] && sql "delete from auth.account_deletion_requests where user_id in ('$PID', '$PID2')" > /dev/null
  remove_user "$PERSON"; remove_user "$SECOND"
  rm -rf "$WORK"
}
trap cleanup EXIT
remove_user "$PERSON"; remove_user "$SECOND"

login "$ADMIN" /admin/ 1234567890 > /dev/null
SOLE_ID=$(user_id "$SOLE_ADMIN")

echo "1. Подписчик и люди"
# Ключ подписи появляется при создании подписки, поэтому подписка — до запуска приёмника (первые события придут после его старта).
RECEIVER_URL="http://host.docker.internal:$PORT/hook"
SUBSCRIPTION='{"name":"check-account-deletion","url":"'$RECEIVER_URL'",'$SUBSCRIPTION_TYPES'}'
api "$ADMIN" POST /auth/admin/subscriptions "$SUBSCRIPTION" > /dev/null
SECRET=$(field 'r["secret"]'); SUB_ID=$(field 'r["subscription"]["id"]')
check "подписка создана (ключ whsec_…)" "$(starts "$SECRET" whsec_)" whsec_
: > "$EVENTS"; echo 0 > "$FAILS"
python3 "$(dirname "$0")/webhook-receiver.py" "$PORT" "$EVENTS" "$FAILS" "$SECRET" &
RECEIVER_PID=$!
sleep 1
check "человек создан" "$(create_user "$PERSON")" 201
check "второй человек создан" "$(create_user "$SECOND")" 201
PID=$(user_id "$PERSON"); PID2=$(user_id "$SECOND")
login "$JAR" /me/ "$PERSON" > /dev/null
login "$JAR2" /me/ "$SECOND" > /dev/null
login "$JAR_SOLE" /me/ "$SOLE_ADMIN" > /dev/null

echo "2. Запрос: подтверждение, срок, аккаунт работает"
check "запроса нет" "$(api "$JAR" GET /me/account-deletion) $(field 'r["status"]') $(field 'r["graceDays"]')" "200 ok none 14"
check "без подтверждения — отказ" "$(api "$JAR" POST /me/account-deletion "$NOT_CONFIRMED")" "400 account_deletion.confirmation_required"
check "без тела подтверждения — отказ" "$(api "$JAR" POST /me/account-deletion "$EMPTY_BODY")" "400 account_deletion.confirmation_required"
check "запрошено" "$(api "$JAR" POST /me/account-deletion "$CONFIRM") $(field 'r["status"]')" "200 ok pending"
SCHEDULED=$(field 'r["scheduledAt"]')
check "срок — через 14 дней" "$(python3 -c '
import re, sys; from datetime import datetime, timezone
d = datetime.fromisoformat(re.sub(r"(\.\d{6})\d+", r"\1", sys.argv[1]).replace("Z", "+00:00")); days = (d - datetime.now(timezone.utc)).total_seconds() / 86400
print(13.99 < days < 14.01)' "$SCHEDULED")" True
check "аккаунт пока работает (профиль открывается)" "$(status "$JAR" GET /me/profile)" 200
check "состояние в кабинете — pending" "$(status_of "$JAR")" pending
check "в карточке админки — «удаление запланировано»" "$(api "$ADMIN" GET "/auth/admin/users/$PID") $(field 'r["deletionScheduledAt"]')" "200 ok $SCHEDULED"
check "повторный запрос не двигает срок" "$(api "$JAR" POST /me/account-deletion "$CONFIRM") $(field 'r["scheduledAt"]')" "200 ok $SCHEDULED"
check "в базе одна ожидающая запись, без телефона и почты" \
  "$(sql "select count(*) from auth.account_deletion_requests where user_id = '$PID' and status = 'Pending'") $(sql "select count(*) from auth.account_deletion_requests t where t::text like '%$PERSON%'")" "1 0"

echo "3. Отмена и повторный запрос"
check "отменено" "$(api "$JAR" DELETE /me/account-deletion) $(field 'r["status"]')" "200 ok none"
check "в карточке админки удаления нет" "$(api "$ADMIN" GET "/auth/admin/users/$PID") $(field 'r["deletionScheduledAt"]')" "200 ok None"
check "обработчик ничего не удаляет: срок вышел бы, но запрос отменён" "$(due "$PID")" ""
check "повторно запрошено после отмены" "$(api "$JAR" POST /me/account-deletion "$CONFIRM") $(field 'r["status"]')" "200 ok pending"

echo "4. Единственный админ приложения"
check "последний админ $APP — отказ" "$(api "$JAR_SOLE" POST /me/account-deletion "$CONFIRM")" "409 account_deletion.last_admin"
check "в отказе сказано, что делать" "$(python3 -c "
import json; m=json.load(open('$WORK/r.json'))['error']['messages'][0]['message']; print('Передайте права' in m and 'единственный администратор' in m)")" True
check "запрос не создан" "$(sql "select count(*) from auth.account_deletion_requests where user_id = '$SOLE_ID'")" 0

echo "5. Срок вышел: пользователь удаляется, подписчик получает user.deleted"
check "срок сдвинут в базе" "$(due "$PID")" 1
check "обработчик удалил пользователя в Keycloak (до ~1 мин)" "$(wait_until 90 gone "$PERSON" && echo да)" да
check "запрос выполнен" "$(sql "select status from auth.account_deletion_requests where user_id = '$PID' and status = 'Completed'")" Completed
check "подписчик получил user.deleted" "$(wait_until 60 got_deleted && echo да)" да
sleep 15 # опрос журнала Keycloak (раз в 5 с) видит то же удаление — второго события быть не должно
check "user.deleted — ровно один раз" "$(ev 'len([x for x in accepted if x["type"]=="user.deleted" and x["body"]["userId"]=="'"$PID"'"])')" 1
check "в событии — источник «сам человек»" "$(ev '[x for x in accepted if x["type"]=="user.deleted" and x["body"]["userId"]=="'"$PID"'"][0]["body"]["data"]["source"]')" self_service
check "в событии нет телефона" "$(python3 -c "print(sum(1 for l in open('$EVENTS') if '$PERSON' in l))")" 0

echo "6. Журнал: запись об удалении без телефона и почты"
api "$ADMIN" GET "/auth/admin/audit?objectId=$PID&pageSize=100" > /dev/null
check "записи: запросил, отменил, запросил, удалён" \
  "$(python3 -c "
import json; r=json.load(open('$WORK/r.json'))['result']['items']
print(','.join(sorted(i['action'] for i in r)))")" "AccountDeleted,AccountDeletionCancelled,AccountDeletionRequested,AccountDeletionRequested"
check "в записях об этом человеке нет его номера, имени объекта и исполнителя" \
  "$(python3 -c "
import json; r=json.load(open('$WORK/r.json'))['result']['items']
print(all(i['objectName'] is None and i['actorName'] is None and '$PERSON' not in json.dumps(i) for i in r))")" True
check "«аккаунт удалён» записан без исполнителя-человека" "$(python3 -c "
import json; r=json.load(open('$WORK/r.json'))['result']['items']
print([i['actorId'] for i in r if i['action']=='AccountDeleted'][0])")" None

echo "7. К сроку человек стал единственным админом — не удаляется"
admin_login
check "второму выдана роль admin в $APP" "$(api "$ADMIN" PUT "/auth/admin/apps/$APP/users/$PID2/roles" "$ROLES_ADMIN")" "200 ok"
: > "$JAR2"; login "$JAR2" /me/ "$SECOND" > /dev/null # роли изменились — прежний токен недействителен, входим заново
check "запрос принят: админов двое" "$(api "$JAR2" POST /me/account-deletion "$CONFIRM") $(field 'r["status"]')" "200 ok pending"
SOLE_ROLES_TAKEN=1
admin_login
check "у прежнего админа роль снята" "$(api "$ADMIN" PUT "/auth/admin/apps/$APP/users/$SOLE_ID/roles" "$ROLES_NONE")" "200 ok"
check "срок сдвинут в базе" "$(due "$PID2")" 1
check "обработчик остановил удаление (до ~1 мин)" "$(wait_until 90 second_blocked && echo да)" да
check "пользователь на месте" "$([ -n "$(user_id "$SECOND")" ] && echo да)" да
check "в кабинете — остановлено, названо приложение" "$(api "$JAR2" GET /me/account-deletion) $(field 'r["status"]') $(field 'len(r["blockedApps"])')" "200 ok blocked 1"
check "подписчик user.deleted по нему не получил" "$(ev 'any(x["type"]=="user.deleted" and x["body"]["userId"]=="'"$PID2"'" for x in accepted)')" False
check "в журнале AccountDeletionBlocked" "$(api "$ADMIN" GET "/auth/admin/audit?objectId=$PID2&action=AccountDeletionBlocked" > /dev/null; field 'len(r["items"])')" 1
admin_login
check "роль возвращена прежнему админу" "$(api "$ADMIN" PUT "/auth/admin/apps/$APP/users/$SOLE_ID/roles" "$ROLES_ADMIN")" "200 ok"
SOLE_ROLES_TAKEN=""

echo "8. Метрики и журнал сервиса"
M=$(curl -s "$METRICS/metrics")
for result in requested cancelled completed blocked; do
  check "метрика account_deletions{$result} есть" "$(echo "$M" | grep -c "^auth_account_deletions_total{result=\"$result\"} [1-9]")" 1
done
LOGS=$(dc logs --no-color auth-service 2> /dev/null)
check "в журнале сервиса нет номера человека" "$(echo "$LOGS" | grep -c -F -e "$PERSON")" 0
check "в метриках нет номеров и id" "$(echo "$M" | grep -c -e "$PERSON" -e "$PID")" 0

summary
