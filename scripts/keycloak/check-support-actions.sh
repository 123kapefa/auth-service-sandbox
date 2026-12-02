#!/usr/bin/env bash
# Проверка 16.2 и 16.3: поддержка в админке делает за человека то, что он делает сам.
#   16.2 — смена номера (PUT /auth/admin/users/{id}/phone, право users.phone.change): тот же формат и правила, что у человека (E.164, другой номер, не занят,
#          не чаще раза в сутки), не себе, права; логин-номер меняется, старые сессии умирают сразу, новый номер входит, старый — нет; письмо на подтверждённую
#          почту (в Mailpit — с номером без середины), без почты — запись в журнале «no_email»; журнал с прежним и новым номером; подписчик получает user.phone_changed
#          с source=support.
#   16.3 — отвязка внешнего входа (DELETE /auth/admin/users/{id}/external-logins/{provider}, право users.credentials.manage): правило «последний способ» как в
#          кабинете (отказ sign_in_methods.last_method, привязка остаётся), письмо человеку, запись в журнале, все сессии человека завершены.
#   Только покупателям: сотруднику (у кого есть роли в приложении) номер за него не меняется — 403 users.staff_forbidden. Ответ действий честно несёт итог: notice
#   (email, no_email, failed) и sessionsEnded. Человек сам не меняет логин (миграция 0008 держит это профилем пользователя): профиль, закрытый Account REST API и
#   страница UPDATE_PROFILE, которая не принимает отправленный логин.
# Метрики support_actions и support_notices растут, а номеров и id в метриках и в журнале сервиса нет (этап 15).
# Приёмник вебхуков — scripts/keycloak/webhook-receiver.py на этой машине (сервис в Docker ходит к нему по host.docker.internal), как в check-account-deletion.sh.
# Запуск: стенд поднят (docker compose up -d --build --wait: сервис :8080, Keycloak :8180, Mailpit :8025, заглушка телефонии :8190), затем
#   scripts/keycloak/check-support-actions.sh
# Люди — свои пользователи песочницы вне основных (PERSON_A и PERSON_B — номера, EXTERNAL_ONLY — логин без номера, почты и пароля, только внешний вход; пароль
# $PASSWORD): скрипт заводит и удаляет их сам. Сессия админа проекта (1234567890) каждый раз входит заново — действия требуют входа не старше 5 минут.
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"

KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
MAILPIT="${MAILPIT:-http://localhost:${MAILPIT_UI_PORT:-8025}}"
METRICS="${METRICS:-http://127.0.0.1:${AUTH_METRICS_PORT:-9100}}"
REALM=sandbox
PORT="${RECEIVER_PORT:-18102}"
PERSON_A="${PERSON_A:-79990009161}"
PERSON_B="${PERSON_B:-79990009162}"
A_NEW=79990009271
A_NEW_AGAIN=79990009173
EXTERNAL_ONLY=supportcheck-external
EMAIL_A=support-check-a@sandbox.test
APP_ADMIN=79990000007
EVENTS="$WORK/events.jsonl"
FAILS="$WORK/fail-first"
dc() { docker compose --project-directory "$ROOT" "$@"; }

require_service
command -v python3 > /dev/null || { echo "нужен python3"; exit 1; }
[ "$(curl -s -o /dev/null -w '%{http_code}' "$MAILPIT/livez")" = 200 ] || [ "$(curl -s -o /dev/null -w '%{http_code}' "$MAILPIT/api/v1/info")" = 200 ] \
  || { echo "Mailpit не отвечает на $MAILPIT"; exit 1; }

# Тела запросов — в переменных одинарными кавычками: JSON с кавычками внутри "$(...)" в bash 3.2 (macOS) ломает аргументы (brace-expansion).
PHONE_BAD='{"phone":"abc"}'
PHONE_EMPTY='{"phone":""}'
PHONE_A_SAME='{"phone":"+'$PERSON_A'"}'
PHONE_TAKEN='{"phone":"8 (999) 000-91-62"}'
PHONE_A_NEW='{"phone":"+7 (999) 000-92-71"}'
PHONE_A_AGAIN='{"phone":"'$A_NEW_AGAIN'"}'
PHONE_B_NEW='{"phone":"'$PERSON_A'"}'
SUBSCRIPTION_TYPES='"eventTypes":["user.phone_changed"]'
LINK_BODY='{"userId":"support-check","userName":"support-check"}'

admin_api() { curl -s -H "Authorization: Bearer $(master_token < /dev/null)" -H 'Content-Type: application/json' "$@"; }
user_id() { admin_api "$KC/admin/realms/$REALM/users?username=$1&exact=true" | python3 -c 'import json,sys; u=json.load(sys.stdin); print(u[0]["id"] if u else "")'; }
remove_user() { local id; id=$(user_id "$1"); [ -z "$id" ] || admin_api -X DELETE "$KC/admin/realms/$REALM/users/$id" > /dev/null; }
# create_user <логин> <почта или -> <телефон или -> <пароль или -> — пользователь песочницы; телефон — атрибут phone, почта — подтверждённая
create_user() {
  python3 -c 'import json,sys
u, email, phone, password = sys.argv[1:5]
body = {"username": u, "enabled": True, "attributes": {"active_mode": ["customer"]}}
if email != "-": body.update({"email": email, "emailVerified": True})
if phone != "-": body["attributes"]["phone"] = ["+" + phone]
if password != "-": body["credentials"] = [{"type": "password", "value": password, "temporary": False}]
print(json.dumps(body))' "$@" | admin_api -o /dev/null -w '%{http_code}' -d @- "$KC/admin/realms/$REALM/users"
}
# kc_user <id> <python-выражение над u> — поле пользователя в Keycloak
kc_user() { admin_api "$KC/admin/realms/$REALM/users/$1" | python3 -c "import json,sys; u=json.load(sys.stdin); print($2)"; }
# links <id> — привязанные внешние входы через запятую
links() { admin_api "$KC/admin/realms/$REALM/users/$1/federated-identity" | python3 -c 'import json,sys; print(",".join(sorted(l["identityProvider"] for l in json.load(sys.stdin))))'; }
# link <id> <провайдер> — привязать внешний вход (как после входа через провайдера)
link() { admin_api -o /dev/null -w '%{http_code}' -X POST --data-raw "$LINK_BODY" "$KC/admin/realms/$REALM/users/$1/federated-identity/$2"; }

# admin_login — свежий вход админа проекта (новый jar, без SSO)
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
# field_error <python-выражение над первым сообщением ошибки m> — из последнего ответа
field_error() { python3 -c "import json; m=json.load(open('$WORK/r.json'))['error']['messages'][0]; print($1)"; }
# audit <id> <действие> <python-выражение над первой записью i> — запись журнала админки
audit() { api "$ADMIN" GET "/auth/admin/audit?objectId=$1&action=$2&pageSize=5" > /dev/null; field "(lambda i: $3)(r['items'][0])"; }
# mails <почта> <тема> — сколько писем с такой темой пришло на адрес
mails() {
  curl -s "$MAILPIT/api/v1/search?query=to:$1" | python3 -c '
import json,sys
print(sum(1 for m in json.load(sys.stdin)["messages"] if m["Subject"] == sys.argv[1]))' "$2"
}
# mail_text <почта> <тема> — текст последнего письма с такой темой (ждём до 10 секунд)
mail_text() {
  local i text
  for i in 1 2 3 4 5 6 7 8 9 10; do
    text=$(curl -s "$MAILPIT/api/v1/search?query=to:$1" | python3 -c '
import json,sys,urllib.request
found = [m for m in json.load(sys.stdin)["messages"] if m["Subject"] == sys.argv[3]]
if found:
    print(" ".join(json.load(urllib.request.urlopen(sys.argv[2] + "/api/v1/message/" + found[0]["ID"]))["Text"].split()))' "$1" "$MAILPIT" "$2")
    [ -n "$text" ] && { echo "$text"; return; }
    sleep 1
  done
  echo "письма нет"
}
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
got_event() { [ "$(ev 'any(x["type"]=="user.phone_changed" and x["body"]["userId"]=="'"$AID"'" for x in accepted)')" = True ]; }

ADMIN="$WORK/admin"; : > "$ADMIN"
MANAGER="$WORK/manager"; : > "$MANAGER"
APP_ADMIN_JAR="$WORK/app-admin"; : > "$APP_ADMIN_JAR"
A1="$WORK/a1"; : > "$A1"
A2="$WORK/a2"; : > "$A2"
A3="$WORK/a3"; : > "$A3"
RECEIVER_PID="" SUB_ID="" AID="" BID="" CID=""
cleanup() {
  [ -n "$RECEIVER_PID" ] && kill "$RECEIVER_PID" 2> /dev/null
  [ -n "$SUB_ID" ] && admin_login && api "$ADMIN" DELETE "/auth/admin/subscriptions/$SUB_ID" > /dev/null
  for login_name in "$PERSON_A" "$A_NEW" "$A_NEW_AGAIN" "$PERSON_B" "$EXTERNAL_ONLY"; do remove_user "$login_name"; done
  curl -s -X DELETE "$MAILPIT/api/v1/search?query=to:$EMAIL_A" > /dev/null
  rm -rf "$WORK"
}
trap cleanup EXIT
for login_name in "$PERSON_A" "$A_NEW" "$A_NEW_AGAIN" "$PERSON_B" "$EXTERNAL_ONLY"; do remove_user "$login_name"; done
curl -s -X DELETE "$MAILPIT/api/v1/search?query=to:$EMAIL_A" > /dev/null

admin_login
ADMIN_ID=$(api "$ADMIN" GET "/auth/admin/users?search=71234567890" > /dev/null; field 'r["items"][0]["id"]')
MANAGER_ID=$(api "$ADMIN" GET "/auth/admin/users?search=70987654321" > /dev/null; field 'r["items"][0]["id"]')

echo "1. Подписчик и люди"
# Ключ подписи появляется при создании подписки, поэтому подписка — до запуска приёмника.
RECEIVER_URL="http://host.docker.internal:$PORT/hook"
SUBSCRIPTION='{"name":"check-support-actions","url":"'$RECEIVER_URL'",'$SUBSCRIPTION_TYPES'}'
api "$ADMIN" POST /auth/admin/subscriptions "$SUBSCRIPTION" > /dev/null
SECRET=$(field 'r["secret"]'); SUB_ID=$(field 'r["subscription"]["id"]')
check "подписка создана (ключ whsec_…)" "$(starts "$SECRET" whsec_)" whsec_
: > "$EVENTS"; echo 0 > "$FAILS"
python3 "$(dirname "$0")/webhook-receiver.py" "$PORT" "$EVENTS" "$FAILS" "$SECRET" &
RECEIVER_PID=$!
sleep 1
check "человек A (номер, подтверждённая почта, пароль) создан" "$(create_user "$PERSON_A" "$EMAIL_A" "$PERSON_A" "$PASSWORD")" 201
check "человек B (номер, пароль, без почты) создан" "$(create_user "$PERSON_B" - "$PERSON_B" "$PASSWORD")" 201
check "человек C (только внешний вход: ни номера, ни почты, ни пароля) создан" "$(create_user "$EXTERNAL_ONLY" - - -)" 201
AID=$(user_id "$PERSON_A"); BID=$(user_id "$PERSON_B"); CID=$(user_id "$EXTERNAL_ONLY")
check "у A привязаны Яндекс ID и Госуслуги" "$(link "$AID" yandex) $(link "$AID" esia) $(links "$AID")" "204 204 esia,yandex"
check "у C привязаны Госуслуги" "$(link "$CID" esia) $(links "$CID")" "204 esia"
login "$A1" /me/ "$PERSON_A" > /dev/null
login "$A2" /me/ "$PERSON_A" > /dev/null
check "у A две сессии, обе работают" "$(status "$A1" GET /me/profile) $(status "$A2" GET /me/profile)" "200 200"
login "$MANAGER" /me/ 0987654321 > /dev/null
login "$APP_ADMIN_JAR" /me/ "$APP_ADMIN" > /dev/null

echo "2. Смена номера: права и отказы"
check "менеджер сменить номер не может — 403" "$(api "$MANAGER" PUT "/auth/admin/users/$AID/phone" "$PHONE_A_NEW")" "403 auth.permission_missing"
check "админ приложения manager-1c (не проекта) — 403" "$(api "$APP_ADMIN_JAR" PUT "/auth/admin/users/$AID/phone" "$PHONE_A_NEW")" "403 auth.permission_missing"
check "менеджер не отвяжет внешний вход — 403" "$(api "$MANAGER" DELETE "/auth/admin/users/$AID/external-logins/yandex")" "403 auth.permission_missing"
check "админ приложения не отвяжет внешний вход — 403" "$(api "$APP_ADMIN_JAR" DELETE "/auth/admin/users/$AID/external-logins/yandex")" "403 auth.permission_missing"
check "без входа — 401" "$(: > "$WORK/nobody"; status "$WORK/nobody" PUT "/auth/admin/users/$AID/phone")" 401
check "номер не указан — 400" "$(api "$ADMIN" PUT "/auth/admin/users/$AID/phone" "$PHONE_EMPTY")" "400 value.is.required"
check "не номер — 400" "$(api "$ADMIN" PUT "/auth/admin/users/$AID/phone" "$PHONE_BAD")" "400 invalid.format"
check "тот же номер — 409" "$(api "$ADMIN" PUT "/auth/admin/users/$AID/phone" "$PHONE_A_SAME")" "409 users.phone_same"
check "номер занят другим (8 (999) 000-91-62 — это B) — 409" "$(api "$ADMIN" PUT "/auth/admin/users/$AID/phone" "$PHONE_TAKEN")" "409 users.phone_taken"
check "сотруднику (менеджер) номер не меняется — 403 users.staff_forbidden (иначе подконтрольный номер = вход под служебным аккаунтом)" \
  "$(api "$ADMIN" PUT "/auth/admin/users/$MANAGER_ID/phone" "$PHONE_A_NEW")" "403 users.staff_forbidden"
check "в отказе — что делать вместо: кабинет сотрудника или консоль Keycloak" "$(field_error 'm["message"].count("кабинете") + m["message"].count("Keycloak")')" 2
check "себе номер менять нельзя — 403" "$(api "$ADMIN" PUT "/auth/admin/users/$ADMIN_ID/phone" "$PHONE_A_NEW")" "403 users.self_sign_in"
check "нет такого человека — 404" "$(api "$ADMIN" PUT "/auth/admin/users/00000000-0000-0000-0000-000000000001/phone" "$PHONE_A_NEW")" "404 users.not_found"
check "отказы ничего не изменили: номер и сессии на месте" "$(kc_user "$AID" 'u["username"]') $(status "$A1" GET /me/profile) $(status "$A2" GET /me/profile)" "$PERSON_A 200 200"
check "отказы не оставили записей в журнале" "$(api "$ADMIN" GET "/auth/admin/audit?objectId=$AID&action=UserPhoneChanged&pageSize=5" > /dev/null; field 'len(r["items"])')" 0

echo "3. Смена номера: человек A (с почтой)"
check "номер изменён (ввели +7 (999) 000-92-71) — в ответе карточка с новым логином и телефоном, письмо ушло (notice=email), сессии завершены" \
  "$(api "$ADMIN" PUT "/auth/admin/users/$AID/phone" "$PHONE_A_NEW") $(field 'r["user"]["username"] + " " + r["user"]["phone"] + " " + r["notice"] + " " + str(r["sessionsEnded"])')" "200 ok $A_NEW +$A_NEW email True"
check "в Keycloak: логин — новый номер, атрибуты phone и phone_previous" \
  "$(kc_user "$AID" 'u["username"] + " " + u["attributes"]["phone"][0] + " " + u["attributes"]["phone_previous"][0]')" "$A_NEW +$A_NEW +$PERSON_A"
check "в Keycloak записана дата смены (phone_changed_at)" "$(kc_user "$AID" '"phone_changed_at" in u["attributes"]')" True
check "обе старые сессии A завершены сразу (401)" "$(status "$A1" GET /me/profile) $(status "$A2" GET /me/profile)" "401 401"
: > "$A3"; login "$A3" /me/ "$A_NEW" > /dev/null
check "новым номером войти можно" "$(status "$A3" GET /me/profile)" 200
check "старым номером войти нельзя" "$(login "$WORK/old" /me/ "$PERSON_A" | grep -c keycloak)" 1
check "повторная смена — не чаще раза в сутки — 409" "$(api "$ADMIN" PUT "/auth/admin/users/$AID/phone" "$PHONE_A_AGAIN")" "409 users.phone_too_often"
check "в отказе — как поправить ошибку (после времени; лимит один и у человека)" "$(field_error '"с ошибкой" in m["message"] and "после" in m["message"]')" True
check "отказ ничего не изменил: логин A" "$(kc_user "$AID" 'u["username"]')" "$A_NEW"

echo "4. Письмо человеку"
TEXT=$(mail_text "$EMAIL_A" "Номер телефона изменён")
check "письмо о смене номера пришло на почту A (одно)" "$(mails "$EMAIL_A" 'Номер телефона изменён')" 1
check "в письме — новый номер без середины" "$(echo "$TEXT" | grep -c -F '+7 *** ***-**-71')" 1
check "в письме сказано, что номер изменила поддержка" "$(echo "$TEXT" | grep -c -F 'Поддержка')" 1
check "в письме нет полного номера, ни нового, ни старого" "$(echo "$TEXT" | grep -c -F -e "$A_NEW" -e "$PERSON_A")" 0

echo "5. Журнал: прежний и новый номер, кто сделал"
check "запись UserPhoneChanged: старый → новый, источник support, письмо email" \
  "$(audit "$AID" UserPhoneChanged 'i["changes"]["phone"]["old"] + " → " + i["changes"]["phone"]["new"] + " " + i["changes"]["source"] + " " + i["changes"]["notice"]')" \
  "+$PERSON_A → +$A_NEW support email"
check "в записи исполнитель — админ, объект — A" "$(audit "$AID" UserPhoneChanged 'str(i["actorId"] == "'"$ADMIN_ID"'") + " " + str(i["objectId"] == "'"$AID"'")')" "True True"

echo "6. Человек B без почты: номер, который освободил A"
check "B получает прежний номер A — 200 (номер свободен); в ответе честно: письмо не отправлено (notice=no_email)" \
  "$(api "$ADMIN" PUT "/auth/admin/users/$BID/phone" "$PHONE_B_NEW") $(field 'r["user"]["username"] + " " + r["notice"] + " " + str(r["sessionsEnded"])')" "200 ok $PERSON_A no_email True"
check "в журнале: письма нет — no_email, прежний номер B записан" \
  "$(audit "$BID" UserPhoneChanged 'i["changes"]["notice"] + " " + i["changes"]["phone"]["old"]')" "no_email +$PERSON_B"
check "SMS на новый номер не уходило" "$(phone_count "$PERSON_A" sms)" 0
check "B входит новым номером" "$(: > "$WORK/b"; login "$WORK/b" /me/ "$PERSON_A" > /dev/null; status "$WORK/b" GET /me/profile)" 200

echo "7. Подписчик получает user.phone_changed"
check "событие дошло до подписчика (до ~1 мин)" "$(wait_until 60 got_event && echo да)" да
check "в событии — источник support, старый и новый номер" \
  "$(ev '" ".join((lambda d: [d["source"], d["phone"]["old"], d["phone"]["new"]])([y for y in accepted if y["type"]=="user.phone_changed" and y["body"]["userId"]=="'"$AID"'"][0]["body"]["data"]))')" \
  "support +$PERSON_A +$A_NEW"

echo "8. Отвязка внешнего входа"
admin_login
check "у C Госуслуги — последний способ входа: отвязать нельзя — 409" "$(api "$ADMIN" DELETE "/auth/admin/users/$CID/external-logins/esia")" "409 sign_in_methods.last_method"
check "привязка C осталась, записи в журнале нет" "$(links "$CID") $(api "$ADMIN" GET "/auth/admin/audit?objectId=$CID&action=UserExternalLoginUnlinked&pageSize=5" > /dev/null; field 'len(r["items"])')" "esia 0"
check "не привязанный провайдер — 404" "$(api "$ADMIN" DELETE "/auth/admin/users/$CID/external-logins/yandex")" "404 sign_in_methods.not_linked"
check "себе отвязывать нельзя — 403" "$(api "$ADMIN" DELETE "/auth/admin/users/$ADMIN_ID/external-logins/yandex")" "403 users.self_sign_in"
: > "$A3"; login "$A3" /me/ "$A_NEW" > /dev/null
check "сессия A до отвязки работает" "$(status "$A3" GET /me/profile)" 200
BEFORE_MAILS=$(mails "$EMAIL_A" 'Способы входа изменены')
check "Яндекс ID отвязан (остались Госуслуги) — ответ: способы входа, уведомление ушло, сессии завершены" \
  "$(api "$ADMIN" DELETE "/auth/admin/users/$AID/external-logins/yandex") $(field 'str(r["methods"]["linkedProviders"]) + " " + r["notice"] + " " + str(r["sessionsEnded"])')" "200 ok ['esia'] email True"
check "в Keycloak привязан только esia" "$(links "$AID")" esia
check "все сессии A завершены (401)" "$(status "$A3" GET /me/profile)" 401
check "письмо «Способы входа изменены» пришло" "$(mail_text "$EMAIL_A" 'Способы входа изменены' | grep -c -F 'Яндекс')" 1
check "писем стало на одно больше" "$(mails "$EMAIL_A" 'Способы входа изменены')" "$((BEFORE_MAILS + 1))"
check "журнал: UserExternalLoginUnlinked — провайдер, источник, письмо" \
  "$(audit "$AID" UserExternalLoginUnlinked 'i["changes"]["provider"] + " " + i["changes"]["source"] + " " + i["changes"]["notice"]')" "yandex support email"
check "Госуслуги у A тоже можно отвязать (есть пароль)" "$(api "$ADMIN" DELETE "/auth/admin/users/$AID/external-logins/esia") $(field 'r["methods"]["linkedProviders"]')" "200 ok []"

echo "9. Человек сам не меняет логин (держится на профиле пользователя: username и phone правит только admin)"
# Профиль — состояние; Account REST API — закрыт целиком; страница UPDATE_PROFILE показывает логин только для чтения, а отправленный логин и phone не принимает.
PROFILE_STATE=$(admin_api "$KC/admin/realms/$REALM/users/profile" | python3 -c '
import json,sys
p=json.load(sys.stdin); a={x["name"]: x for x in p["attributes"]}
print(a["username"].get("permissions",{}).get("edit"), "phone" in a or p.get("unmanagedAttributePolicy") != "ENABLED")')
check "профиль: username правит только admin; phone неуправляемый — не ENABLED" "$PROFILE_STATE" "['admin'] True"
USER_TOKEN=$(curl -s -d grant_type=password -d client_id=dev-cli -d "username=$PERSON_A" -d "password=$PASSWORD" "$KC/realms/$REALM/protocol/openid-connect/token" | python3 -c 'import json,sys; print(json.load(sys.stdin).get("access_token",""))')
check "у человека есть токен (dev-cli, пароль)" "$([ -n "$USER_TOKEN" ] && echo да)" да
check "Account REST API закрыт: смена логина через него — 404 «account management not enabled»" \
  "$(curl -s -o "$WORK/acc.json" -w '%{http_code}' -X POST -H "Authorization: Bearer $USER_TOKEN" -H 'Content-Type: application/json' -d '{"username":"hacked-by-user"}' "$KC/realms/$REALM/account") $(python3 -c "import json; print(json.load(open('$WORK/acc.json')).get('error'))")" \
  "404 account management not enabled"
JP="$WORK/profile"; : > "$JP"
curl -s -o /dev/null -D "$WORK/hp" -b "$JP" -c "$JP" "$API/auth/login?return_to=/me/"
curl -s -o "$WORK/pp.html" -D "$WORK/hp" -b "$JP" -c "$JP" "$(header "$WORK/hp" location)&kc_action=UPDATE_PROFILE"
curl -s -o "$WORK/pp.html" -D "$WORK/hp" -b "$JP" -c "$JP" --data-urlencode "username=$PERSON_A" --data-urlencode "password=$PASSWORD" "$(form_action "$WORK/pp.html")"
curl -s -o "$WORK/pp.html" -D "$WORK/hp" -b "$JP" -c "$JP" "$(header "$WORK/hp" location)"
check "действие UPDATE_PROFILE: страница профиля, логин — только для чтения" \
  "$(kc_page "$WORK/pp.html") $(kc "$WORK/pp.html" '[a["readOnly"] for a in c["profile"]["attributes"] if a["name"] == "username"][0]')" "login-update-profile.ftl True"
curl -s -o "$WORK/pp2.html" -D "$WORK/hp" -b "$JP" -c "$JP" --data-urlencode "username=hacked-by-user" --data-urlencode "phone=+79990000999" --data-urlencode "firstName=Проверка" "$(form_action "$WORK/pp.html")"
check "отправленный логин не принят: страница осталась, есть ошибка поля" "$(kc_page "$WORK/pp2.html") $([ -n "$(feedback "$WORK/pp2.html")" ] && echo ошибка)" "login-update-profile.ftl ошибка"
check "логин B прежний, пользователя hacked-by-user нет, phone не подменён" \
  "$(kc_user "$BID" 'u["username"] + " " + u["attributes"]["phone"][0]') $(user_id hacked-by-user | wc -c | tr -d ' ')" "$PERSON_A +$PERSON_A 1"

echo "10. Метрики и журнал сервиса"
M=$(curl -s "$METRICS/metrics")
check "метрика support_actions{phone_change, ok}" "$(echo "$M" | grep -c '^auth_support_actions_total{.*action="phone_change".*result="ok".*} [1-9]')" 1
check "метрика support_actions{phone_change, refused}" "$(echo "$M" | grep -c '^auth_support_actions_total{.*action="phone_change".*result="refused".*} [1-9]')" 1
check "метрика support_actions{external_unlink, ok}" "$(echo "$M" | grep -c '^auth_support_actions_total{.*action="external_unlink".*result="ok".*} [1-9]')" 1
check "метрика support_actions{external_unlink, refused}" "$(echo "$M" | grep -c '^auth_support_actions_total{.*action="external_unlink".*result="refused".*} [1-9]')" 1
check "метрика support_notices{email}" "$(echo "$M" | grep -c '^auth_support_notices_total{.*result="email".*} [1-9]')" 1
check "в метриках нет номеров и id" "$(echo "$M" | grep -c -e "$PERSON_A" -e "$A_NEW" -e "$AID" -e "$PERSON_B")" 0
LOGS=$(dc logs --no-color auth-service 2> /dev/null)
check "в журнале сервиса нет номеров людей" "$(echo "$LOGS" | grep -c -F -e "$PERSON_A" -e "$A_NEW" -e "$A_NEW_AGAIN" -e "$PERSON_B")" 0

summary
