#!/usr/bin/env bash
# Проверка 14.7: приглашение сотрудника. Админ проекта приглашает по номеру в приложение сервиса входа (роль manager), приглашённый открывает
# ссылку /auth/invite/{token}, входит обычным входом Keycloak — и роль выдаётся сама. Проверяется: ссылка видна только в ответе на создание
# (письмо и SMS по произвольному адресу сервис не рассылает — ссылку передаёт админ, поэтому в Mailpit ничего не ищем); чужой подтверждённый адрес
# приглашение не принимает и не сжигает; роль выдана; повтор ссылки не работает; просроченная и отозванная ссылки не работают; токена нет
# в журнале сервиса; лимит запросов на /auth/invite/* отвечает 429.
# Запуск: стенд поднят (Docker: сервис :8080, Keycloak :8180), затем
#   scripts/keycloak/check-invitations.sh
# Приглашённый — пользователь песочницы с номером INVITEE (по умолчанию 79990000001, пароль $PASSWORD) без роли manager; стороннему
# для проверки «чужой адрес» — STRANGER (по умолчанию 79990000002). Скрипт в конце отзывает свои приглашения и снимает выданную роль.
set -uo pipefail

# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"

APP=sandbox-api
ROLE=manager
INVITEE="${INVITEE:-79990000001}"
STRANGER="${STRANGER:-79990000002}"

require_service
ADMIN="$WORK/admin"; : > "$ADMIN"
login "$ADMIN" /admin/ 1234567890 > /dev/null
trap 'rm -rf "$WORK"' EXIT

# api <метод> <путь> [тело] — печатает «<код> <код ошибки или result>»
api() {
  curl -s -o "$WORK/r.json" -w '%{http_code}' -b "$ADMIN" -X "$1" -H 'Content-Type: application/json' ${3:+-d "$3"} "$API$2"
  printf ' '
  python3 -c '
import json,sys
try: d=json.load(open(sys.argv[1]))
except Exception: print("—"); sys.exit()
print(d["error"]["messages"][0]["code"] if d.get("error") else "ok")' "$WORK/r.json"
}
# field <python-выражение над r> — значение из result последнего ответа
field() { python3 -c "import json,sys; r=json.load(open('$WORK/r.json'))['result']; print($1)"; }
token_of() { basename "$1"; }

# via_invite <jar> <токен> <логин> — открыть ссылку и войти паролем; печатает, куда вернули после callback
via_invite() {
  local jar=$1 h="$WORK/h" page="$WORK/page.html" url action
  : > "$jar"
  curl -s -o /dev/null -D "$h" -b "$jar" -c "$jar" "$API/auth/invite/$2"
  url=$(header "$h" location)
  [ -n "$url" ] || { echo "нет редиректа (статус $(head -1 "$h" | tr -d '\r'))"; return; }
  curl -s -o "$page" -D "$h" -b "$jar" -c "$jar" "$url"
  action=$(form_action "$page")
  curl -s -o "$page" -D "$h" -b "$jar" -c "$jar" --data-urlencode "username=$3" --data-urlencode "password=$PASSWORD" "$action"
  curl -s -o /dev/null -D "$h" -b "$jar" -c "$jar" "$(header "$h" location)"
  header "$h" location
}
roles_of() { # <логин> — роли manager у пользователя через админку
  curl -s -b "$ADMIN" "$API/auth/admin/users?search=%2B$1" | python3 -c '
import json,sys
r=json.load(sys.stdin)["result"]["items"]
print(r[0]["id"] if r else "")'
}
invite() { api POST "/auth/admin/apps/$APP/invitations" "{\"channel\":\"phone\",\"address\":\"+$1\",\"roles\":[\"$ROLE\"]${2:+,\"expiresInDays\":$2}}"; }

echo "1. Создание: ссылка только в ответе, в списке токена нет"
check "создано" "$(invite "$INVITEE")" "200 ok"
LINK=$(field 'r["link"]'); INV=$(field 'r["invitation"]["id"]'); TOKEN=$(token_of "$LINK")
check "ссылка вида /auth/invite/{токен}" "$([[ "$LINK" == */auth/invite/* ]] && echo yes)" yes
check "доставка — вручную (сервис не рассылает)" "$(field 'r["delivery"]')" manual
check "статус — ожидает" "$(field 'r["invitation"]["status"]')" pending
check "список токена не содержит" "$(curl -s -b "$ADMIN" "$API/auth/admin/apps/$APP/invitations" | grep -c -F -e "$TOKEN")" 0
check "второе приглашение на тот же номер — конфликт" "$(invite "$INVITEE")" "409 invitation.already_pending"
check "роль выше своих прав / неизвестная — отказ" \
  "$(api POST "/auth/admin/apps/$APP/invitations" '{"channel":"phone","address":"+79990000099","roles":["no-such-role"]}')" "400 roles.unknown_role"

echo "2. Ссылка открывается без токена в адресе перехода и без кэша"
H="$WORK/h"
curl -s -o /dev/null -D "$H" "$API/auth/invite/$TOKEN"
check "редирект на вход Keycloak" "$([[ "$(header "$H" location)" == */openid-connect/auth* ]] && echo yes)" yes
check "токена нет в адресе перехода" "$(header "$H" location | grep -c -F -e "$TOKEN")" 0
check "Referrer-Policy: no-referrer" "$(header "$H" referrer-policy)" no-referrer
check "неизвестный токен — 404" "$(curl -s -o /dev/null -w '%{http_code}' "$API/auth/invite/not-a-token")" 404

echo "3. Чужой подтверждённый адрес приглашение не принимает и не сжигает"
BACK=$(via_invite "$WORK/stranger" "$TOKEN" "$STRANGER")
check "отказ с кодом адреса" "$([[ "$BACK" == *invitation_error=invitation.address_mismatch* ]] && echo yes)" yes
check "приглашение всё ещё ожидает" "$(curl -s -b "$ADMIN" "$API/auth/admin/apps/$APP/invitations" | python3 -c "
import json,sys; print([i['status'] for i in json.load(sys.stdin)['result'] if i['id']=='$INV'][0])")" pending

echo "4. Приглашённый входит по ссылке — роль выдана"
BACK=$(via_invite "$WORK/invitee" "$TOKEN" "$INVITEE")
check "вернули с invitation=accepted" "$([[ "$BACK" == *invitation=accepted* ]] && echo yes)" yes
USER_ID=$(roles_of "$INVITEE")
check "роль $ROLE выдана" "$(curl -s -b "$ADMIN" "$API/auth/admin/apps/$APP/users/$USER_ID/roles" | python3 -c "
import json,sys; print('$ROLE' in json.load(sys.stdin)['result']['roles'])")" True
check "статус — принято" "$(curl -s -b "$ADMIN" "$API/auth/admin/apps/$APP/invitations" | python3 -c "
import json,sys; print([i['status'] for i in json.load(sys.stdin)['result'] if i['id']=='$INV'][0])")" accepted
check "в журнале InvitationAccepted" "$(curl -s -b "$ADMIN" "$API/auth/admin/audit?action=InvitationAccepted" | python3 -c "
import json,sys; print(any(e['objectId']=='$INV' for e in json.load(sys.stdin)['result']['items']))")" True

echo "5. Повторное использование не работает"
check "ссылка принятого приглашения — 409" "$(curl -s -o /dev/null -w '%{http_code}' "$API/auth/invite/$TOKEN")" 409

echo "6. Отзыв делает ссылку недействительной сразу; повторная отправка даёт новую"
curl -s -b "$ADMIN" -X PUT -H 'Content-Type: application/json' -d '{"roles":[]}' "$API/auth/admin/apps/$APP/users/$USER_ID/roles" > /dev/null # снять роль
check "новое приглашение" "$(invite "$INVITEE")" "200 ok"
INV2=$(field 'r["invitation"]["id"]'); T2=$(token_of "$(field 'r["link"]')")
check "отозвано" "$(api POST "/auth/admin/apps/$APP/invitations/$INV2/revoke")" "200 ok"
check "отозванная ссылка — 409" "$(curl -s -o /dev/null -w '%{http_code}' "$API/auth/invite/$T2")" 409
check "отозванное нельзя отправить заново" "$(api POST "/auth/admin/apps/$APP/invitations/$INV2/resend")" "409 invitation.not_pending"
check "новое приглашение после отзыва" "$(invite "$INVITEE")" "200 ok"
INV3=$(field 'r["invitation"]["id"]'); T3=$(token_of "$(field 'r["link"]')")
check "отправить заново" "$(api POST "/auth/admin/apps/$APP/invitations/$INV3/resend")" "200 ok"
T3B=$(token_of "$(field 'r["link"]')")
check "прежняя ссылка не работает (404)" "$(curl -s -o /dev/null -w '%{http_code}' "$API/auth/invite/$T3")" 404
check "новая работает (302)" "$(curl -s -o /dev/null -w '%{http_code}' "$API/auth/invite/$T3B")" 302
api POST "/auth/admin/apps/$APP/invitations/$INV3/revoke" > /dev/null

echo "7. Просроченная ссылка не работает"
# Срок — не меньше дня; «просрочить» без ожидания можно только в базе сервиса: если psql доступен — двигаем срок, иначе шаг пропускается.
RUNNING=$(docker compose ps --status running --services 2> /dev/null || true) # в переменную: grep -q при pipefail обрывает конвейер
if [ -n "$RUNNING" ] && echo "$RUNNING" | grep -qx postgres; then
  check "новое приглашение" "$(invite "$STRANGER" 1)" "200 ok"
  INV4=$(field 'r["invitation"]["id"]'); T4=$(token_of "$(field 'r["link"]')")
  # Имя пользователя и базы — из окружения самого контейнера (в CI и локально .env разные).
  UPDATED=$(docker compose exec -T postgres sh -c 'psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -tAc "update auth.invitations set expires_at = now() - interval '"'"'1 minute'"'"' where id = '"'"'$0'"'"' returning 1"' "$INV4" 2>&1 | head -n1 | tr -d '[:space:]')
  check "срок приглашения сдвинут в базе" "$UPDATED" 1
  check "просроченная ссылка — 409" "$(curl -s -o /dev/null -w '%{http_code}' "$API/auth/invite/$T4")" 409
else
  echo "  — пропущено: нет доступа к базе сервиса (docker compose, postgres)"
fi

echo "8. Токена нет в журнале сервиса"
if command -v docker > /dev/null && docker compose ps --status running 2> /dev/null | grep -q auth-service; then
  check "в логах сервиса токена нет" "$(docker compose logs auth-service 2>&1 | grep -c -F -e "$TOKEN")" 0
fi

echo "9. Лимит запросов на /auth/invite/*"
# Стенд живёт с огромными лимитами (compose.yaml: RateLimiting__Invite__PermitLimit); рабочий лимит — 20 в минуту с одного IP (appsettings.json).
# Проверка лимита — scripts/keycloak/check-rate-limits.sh на сервисе с рабочими значениями.

summary
