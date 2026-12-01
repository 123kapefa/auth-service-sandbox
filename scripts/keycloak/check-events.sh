#!/usr/bin/env bash
# Проверка этапа 14.2: события пользователя и доступа доставляются подписчикам вебхуком, с подписью и повторами.
# Приёмник — scripts/keycloak/webhook-receiver.py на этой машине (сервис в Docker ходит к нему по host.docker.internal; на стенде разрешены http и внутренние
# адреса: Events__AllowHttp, Events__AllowPrivateAddresses в compose.yaml). Проверяется по порядку:
#   1. админ создаёт подписку, ключ подписи показан один раз и в списке его нет;
#   2. блокировка и разблокировка, закрытие и открытие доступа к приложению, смена ролей — приходят события с подписью, правильным типом, пользователем,
#      приложением и данными; подпись проверяет сам приёмник (HMAC-SHA256 от «время.тело» ключом подписки);
#   3. приёмник отвечает 500 на первые два запроса — событие приходит повторно с тем же id и принимается один раз (повтор не ломает получателя);
#   4. создание и удаление пользователя в Keycloak (консоль, не через сервис) — приходят user.created и user.deleted (опрос журнала Keycloak);
#   5. выключенная подписка не получает ничего;
#   6. в метриках есть доставки (без адресов и названий), в журнале сервиса нет ключа подписи и пути адреса.
# Нужен стенд (docker compose up -d --wait) и python3. Все изменения возвращаются: подписка удалена, пользователь разблокирован, доступ и роли как были.
# Запуск: scripts/keycloak/check-events.sh
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"

KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
METRICS="${METRICS:-http://127.0.0.1:${AUTH_METRICS_PORT:-9100}}"
PORT="${RECEIVER_PORT:-18099}"
RECEIVER_URL="http://host.docker.internal:$PORT/hook?token=URL-SECRET-CHECK"
EVENTS="$WORK/events.jsonl"
FAILS="$WORK/fail-first"
dc() { docker compose --project-directory "$ROOT" "$@"; }

# ev <python-выражение над списком принятых событий e> — значение; список — только принятые (без «нарочно 500»)
ev() {
  python3 -c '
import json,sys
e=[json.loads(l) for l in open(sys.argv[1]) if l.strip()]
accepted=[x for x in e if not x.get("failed")]
failed=[x for x in e if x.get("failed")]
print(eval(sys.argv[2]))' "$EVENTS" "$1" 2> /dev/null
}

# wait_event <секунды> <python-условие над списком принятых e> — ждёт, пока условие станет истинным
wait_event() {
  local seconds=$1 i
  for ((i = 0; i < seconds; i++)); do
    [ "$(ev "bool($2)")" = True ] && return 0
    sleep 1
  done
  return 1
}

api() { # api <jar> <метод> <путь> [тело] — печатает тело ответа
  local args=(-s -b "$1" -X "$2" -H 'Content-Type: application/json')
  [ -n "${4:-}" ] && args+=(-d "$4")
  curl "${args[@]}" "$API$3"
}
jget() { python3 -c 'import json,sys; d=json.loads(sys.argv[1]); r=d.get("result"); print(eval(sys.argv[2]))' "$1" "$2" 2> /dev/null; }

require_service
command -v python3 > /dev/null || { echo "нужен python3"; exit 1; }

SECRET="" SUB_ID="" RECEIVER_PID="" NEW_USER=""
ADMIN="$WORK/admin"; : > "$ADMIN"
ID_CUSTOMER=""
cleanup() {
  [ -n "$RECEIVER_PID" ] && kill "$RECEIVER_PID" 2> /dev/null
  if [ -s "$ADMIN" ]; then
    [ -n "$ID_CUSTOMER" ] && {
      api "$ADMIN" PUT "/auth/admin/users/$ID_CUSTOMER/restriction" '{"restricted":false}' > /dev/null
      api "$ADMIN" PUT "/auth/admin/users/$ID_CUSTOMER/apps/sandbox-bff/access" '{"hasAccess":true}' > /dev/null
      api "$ADMIN" PUT "/auth/admin/apps/sandbox-api/users/$ID_CUSTOMER/roles" '{"roles":[]}' > /dev/null
    }
    [ -n "$SUB_ID" ] && api "$ADMIN" DELETE "/auth/admin/subscriptions/$SUB_ID" > /dev/null
  fi
  [ -n "$NEW_USER" ] && curl -s -o /dev/null -X DELETE -H "Authorization: Bearer $(master_token < /dev/null)" "$KC/admin/realms/sandbox/users/$NEW_USER"
  rm -rf "$WORK"
}
trap cleanup EXIT

echo "1. Подписка"
login "$ADMIN" /me/ 1234567890 > /dev/null   # админ проекта (режим admin)
ID_CUSTOMER=$(curl -s -b "$ADMIN" "$API/auth/admin/users?search=79990000001" | python3 -c 'import json,sys; print(json.load(sys.stdin)["result"]["items"][0]["id"])')
check "покупатель найден" "$([ -n "$ID_CUSTOMER" ] && echo да)" да

# Секрет известен приёмнику заранее нельзя: он появляется при создании подписки. Поэтому сначала создаём подписку на «ещё не запущенный» приёмник
# (первые события придут после его запуска), потом запускаем приёмник с полученным ключом.
CREATED=$(api "$ADMIN" POST /auth/admin/subscriptions "{\"name\":\"check-events\",\"url\":\"$RECEIVER_URL\",\"eventTypes\":[]}")
SECRET=$(jget "$CREATED" 'r["secret"]')
SUB_ID=$(jget "$CREATED" 'r["subscription"]["id"]')
check "ключ подписи показан (whsec_…)" "$(starts "$SECRET" whsec_)" whsec_
check "в списке подписок ключа нет" "$(api "$ADMIN" GET /auth/admin/subscriptions | grep -c "$SECRET")" 0
check "адрес в закрытую сеть не принимается" \
  "$(curl -s -o /dev/null -w '%{http_code}' -b "$ADMIN" -X POST -H 'Content-Type: application/json' -d '{"name":"x","url":"https://169.254.169.254/latest","eventTypes":[]}' "$API/auth/admin/subscriptions")" 400

: > "$EVENTS"; echo 0 > "$FAILS"
python3 "$(dirname "$0")/webhook-receiver.py" "$PORT" "$EVENTS" "$FAILS" "$SECRET" &
RECEIVER_PID=$!
sleep 1

echo "2. События действий админа"
api "$ADMIN" PUT "/auth/admin/users/$ID_CUSTOMER/restriction" '{"restricted":true,"reason":"check-events"}' > /dev/null
check "заблокирован → user.blocked" "$(wait_event 40 'any(x["type"]=="user.blocked" for x in accepted)' && echo да)" да
check "в событии пользователь и причина" "$(ev '[x for x in accepted if x["type"]=="user.blocked"][-1]["body"]["userId"] == "'"$ID_CUSTOMER"'" and [x for x in accepted if x["type"]=="user.blocked"][-1]["body"]["data"]["reason"] == "check-events"')" True
check "id события в теле и в заголовке совпадают" "$(ev '[x for x in accepted if x["type"]=="user.blocked"][-1]["id"] == [x for x in accepted if x["type"]=="user.blocked"][-1]["body"]["id"]')" True
check "версия ключа в заголовке — 1" "$(ev '[x for x in accepted if x["type"]=="user.blocked"][-1]["keyVersion"]')" 1
api "$ADMIN" PUT "/auth/admin/users/$ID_CUSTOMER/restriction" '{"restricted":false}' > /dev/null
check "разблокирован → user.unblocked" "$(wait_event 40 'any(x["type"]=="user.unblocked" for x in accepted)' && echo да)" да

api "$ADMIN" PUT "/auth/admin/users/$ID_CUSTOMER/apps/sandbox-bff/access" '{"hasAccess":false}' > /dev/null
check "доступ закрыт → user.app_access_revoked с приложением" \
  "$(wait_event 40 'any(x["type"]=="user.app_access_revoked" and x["body"]["app"]=="sandbox-bff" for x in accepted)' && echo да)" да
api "$ADMIN" PUT "/auth/admin/users/$ID_CUSTOMER/apps/sandbox-bff/access" '{"hasAccess":true}' > /dev/null
check "доступ открыт → user.app_access_granted" "$(wait_event 40 'any(x["type"]=="user.app_access_granted" for x in accepted)' && echo да)" да

api "$ADMIN" PUT "/auth/admin/apps/sandbox-api/users/$ID_CUSTOMER/roles" '{"roles":["manager"]}' > /dev/null
check "роли изменились → user.roles_changed (выдано manager)" \
  "$(wait_event 40 'any(x["type"]=="user.roles_changed" and "manager" in x["body"]["data"]["granted"] for x in accepted)' && echo да)" да
api "$ADMIN" PUT "/auth/admin/apps/sandbox-api/users/$ID_CUSTOMER/roles" '{"roles":[]}' > /dev/null
# Снятие роли тоже даёт событие: ждём его доставки, иначе сбои из шага 3 достанутся ему, а не проверяемому событию.
check "снятие ролей → второе user.roles_changed" \
  "$(wait_event 40 'sum(1 for x in accepted if x["type"]=="user.roles_changed") >= 2' && echo да)" да

echo "3. Повтор после сбоя получателя"
BEFORE=$(ev 'len(accepted)')
echo 2 > "$FAILS"
api "$ADMIN" PUT "/auth/admin/users/$ID_CUSTOMER/restriction" '{"restricted":true,"reason":"retry"}' > /dev/null
check "после двух отказов событие всё же принято (до ~2 минут)" "$(wait_event 150 'len(accepted) > '"$BEFORE" && echo да)" да
check "было два отказа — с тем же id, что и принятое" "$(ev 'len(failed) == 2 and all(f["id"] == accepted[-1]["id"] for f in failed)')" True
check "принято один раз, не дубль" "$(ev 'accepted[-1]["duplicate"]')" False
check "номер попытки вырос" "$([ "$(ev 'int(accepted[-1]["attempt"])')" -ge 3 ] && echo да)" да
api "$ADMIN" PUT "/auth/admin/users/$ID_CUSTOMER/restriction" '{"restricted":false}' > /dev/null

echo "4. Создание и удаление пользователя в Keycloak"
MASTER=$(master_token)
LOGIN="events$(date +%s)"
curl -s -o /dev/null -X POST -H "Authorization: Bearer $MASTER" -H 'Content-Type: application/json' \
  -d "{\"username\":\"$LOGIN\",\"enabled\":true}" "$KC/admin/realms/sandbox/users"
NEW_USER=$(curl -s -H "Authorization: Bearer $MASTER" "$KC/admin/realms/sandbox/users?username=$LOGIN&exact=true" | python3 -c 'import json,sys; print(json.load(sys.stdin)[0]["id"])')
check "пользователь создан в Keycloak" "$([ -n "$NEW_USER" ] && echo да)" да
check "user.created приходит по журналу Keycloak (опрос каждые 5 с)" \
  "$(wait_event 90 'any(x["type"]=="user.created" and x["body"]["userId"]=="'"$NEW_USER"'" for x in accepted)' && echo да)" да
curl -s -o /dev/null -X DELETE -H "Authorization: Bearer $MASTER" "$KC/admin/realms/sandbox/users/$NEW_USER"
check "user.deleted приходит" "$(wait_event 90 'any(x["type"]=="user.deleted" and x["body"]["userId"]=="'"$NEW_USER"'" for x in accepted)' && echo да)" да
NEW_USER=""
check "о каждом создании — одно событие, повторов нет" "$(ev 'len([x for x in accepted if x["type"]=="user.created" and x["body"]["data"]["source"]=="keycloak"]) == len(set(x["id"] for x in accepted if x["type"]=="user.created"))')" True

echo "5. Выключенная подписка"
api "$ADMIN" PUT "/auth/admin/subscriptions/$SUB_ID" "{\"name\":\"check-events\",\"url\":\"$RECEIVER_URL\",\"eventTypes\":[],\"enabled\":false}" > /dev/null
BEFORE=$(ev 'len(accepted)')
api "$ADMIN" PUT "/auth/admin/users/$ID_CUSTOMER/restriction" '{"restricted":true,"reason":"off"}' > /dev/null
sleep 15
check "выключена — событие не пришло" "$(ev 'len(accepted)')" "$BEFORE"
api "$ADMIN" PUT "/auth/admin/users/$ID_CUSTOMER/restriction" '{"restricted":false}' > /dev/null

echo "6. Метрики и журнал сервиса"
M=$(curl -s "$METRICS/metrics")
check "доставки в метриках есть" "$(echo "$M" | grep -c '^auth_webhook_deliveries_total{result="delivered"} [1-9]')" 1
check "в метриках нет адресов подписчиков" "$(echo "$M" | grep -c 'host.docker.internal')" 0
check "очередь пуста или идёт: auth_outbox_pending есть" "$(echo "$M" | grep -c '^auth_outbox_pending ')" 1
LOGS=$(dc logs --no-color auth-service 2> /dev/null)
check "в журнале сервиса нет ключа подписи" "$(echo "$LOGS" | grep -c "$SECRET")" 0
check "в журнале сервиса нет токена из адреса" "$(echo "$LOGS" | grep -c 'URL-SECRET-CHECK')" 0

echo
echo "Пройдено: $PASS, не пройдено: $FAIL"
[ "$FAIL" -eq 0 ]
