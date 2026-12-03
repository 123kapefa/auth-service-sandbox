#!/usr/bin/env bash
# Проверка 17.2: уведомление о входе с нового устройства.
#   Новое устройство — браузер и система (отпечаток из User-Agent: «Safari · iPhone»), с которых у человека ещё не было входа в окне хранения устройств (180 дней);
#   самый первый вход человека новым не считается. Письмо уходит на подтверждённую почту (в Mailpit) со ссылкой на «Устройства», временем и подсетью IP
#   со скрытыми частями — без точного IP и без номера. На то же устройство (и на новую версию того же браузера) повторно не пишем. Человек выключает
#   уведомление в кабинете (PUT /me/notifications; выключить — после недавнего входа) — писем нет. Не больше 5 писем в сутки человеку
#   (Notifications:NewDeviceMaxPerDay). SMS — только когда подтверждённой почты нет совсем, номер есть и дневной бюджет SMS проекта не исчерпан; бюджет исчерпан или
#   нет ни почты, ни номера — только запись в «Устройствах». Уведомление идёт в фоне: вход не ждёт и от сбоя не зависит. Метрика auth_new_device_notices_total{result},
#   в метриках и журнале сервиса нет почты, номеров и IP. Ссылка на «Устройства» строится от настроенного адреса сервиса (Notifications:PublicBaseUrl), а не от
#   заголовка Host (подмену Host проверяют тесты сервиса: на стенде чужой Host ломает сам вход — адрес возврата строится от него же). «Первый вход» — по возрасту аккаунта, а не по пустому окну устройств: «дремлющий» аккаунт
#   (создан давно, входов в окне нет) получает письмо при любом входе. Выключение уведомлений человеку подтверждается письмом (или SMS).
# Запуск: стенд поднят (docker compose up -d --build --wait: сервис :8080, Keycloak :8180, Mailpit :8025, заглушка телефонии :8190), затем
#   scripts/keycloak/check-new-device.sh
# Люди — свои пользователи песочницы (PERSON_A — номер и подтверждённая почта, PERSON_B — только номер, PERSON_C — только логин, без почты и номера; пароль $PASSWORD):
# скрипт заводит и удаляет их сам; бюджет SMS проекта на время проверки задаёт атрибутом realm (platform.codes.daily-budget) и снимает в конце.
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"

KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
MAILPIT="${MAILPIT:-http://localhost:${MAILPIT_UI_PORT:-8025}}"
METRICS="${METRICS:-http://127.0.0.1:${AUTH_METRICS_PORT:-9100}}"
REALM=sandbox
PERSON_A="${PERSON_A:-79990009181}"
PERSON_B="${PERSON_B:-79990009182}"
PERSON_C=newdevice-check-c
EMAIL_A=new-device-check-a@sandbox.test
SUBJECT='Вход с нового устройства'
SUBJECT_OFF='Уведомления о входах выключены'
PERSON_D=newdevice-check-d    # «дремлющий» аккаунт: создан давно, входов в окне устройств нет
EMAIL_D=new-device-check-d@sandbox.test
FORWARDED_IP=203.0.113.57
dc() { docker compose --project-directory "$ROOT" "$@"; }

# «Устройства»: у каждого свой отпечаток (браузер · система)
MAC_CHROME='Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36'
MAC_CHROME_NEWER='Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/150.0.0.0 Safari/537.36'
IPHONE_SAFARI='Mozilla/5.0 (iPhone; CPU iPhone OS 18_6 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.6 Mobile/15E148 Safari/604.1'
WINDOWS_EDGE='Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36 Edg/141.0.0.0'
LINUX_FIREFOX='Mozilla/5.0 (X11; Linux x86_64; rv:143.0) Gecko/20100101 Firefox/143.0'
ANDROID_CHROME='Mozilla/5.0 (Linux; Android 14; SM-S918B) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Mobile Safari/537.36'
IPAD_SAFARI='Mozilla/5.0 (iPad; CPU OS 18_6 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.6 Mobile/15E148 Safari/604.1'
WINDOWS_YANDEX='Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/138.0.0.0 YaBrowser/25.8.0.0 Safari/537.36'
LINUX_OPERA='Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36 OPR/122.0.0.0'

# Тела запросов — в переменных одинарными кавычками: JSON с кавычками внутри "$(...)" в bash 3.2 (macOS) ломает аргументы.
NOTICES_ON='{"newDevice":true}'
NOTICES_OFF='{"newDevice":false}'
NOTICES_EMPTY='{}'
BUDGET_TINY='{"attributes":{"platform.codes.daily-budget":"1"}}'
BUDGET_DEFAULT='{"attributes":{"platform.codes.daily-budget":""}}'

require_service
command -v python3 > /dev/null || { echo "нужен python3"; exit 1; }
[ "$(curl -s -o /dev/null -w '%{http_code}' "$MAILPIT/livez")" = 200 ] || [ "$(curl -s -o /dev/null -w '%{http_code}' "$MAILPIT/api/v1/info")" = 200 ] \
  || { echo "Mailpit не отвечает на $MAILPIT"; exit 1; }

MASTER=$(master_token)
admin_api() { curl -s -H "Authorization: Bearer $MASTER" -H 'Content-Type: application/json' "$@"; }
user_id() { admin_api "$KC/admin/realms/$REALM/users?username=$1&exact=true" | python3 -c 'import json,sys; u=json.load(sys.stdin); print(u[0]["id"] if u else "")'; }
remove_user() { local id; id=$(user_id "$1"); [ -z "$id" ] || admin_api -X DELETE "$KC/admin/realms/$REALM/users/$id" > /dev/null; }
# create_user <логин> <почта или -> <телефон или -> — пользователь песочницы с паролем $PASSWORD; почта подтверждена, телефон — атрибут phone
create_user() {
  python3 -c 'import json,sys
u, email, phone, password = sys.argv[1:5]
body = {"username": u, "enabled": True, "attributes": {"active_mode": ["customer"]}, "credentials": [{"type": "password", "value": password, "temporary": False}]}
if email != "-": body.update({"email": email, "emailVerified": True})
if phone != "-": body["attributes"]["phone"] = ["+" + phone]
print(json.dumps(body))' "$1" "$2" "$3" "$PASSWORD" | admin_api -o /dev/null -w '%{http_code}' -d @- "$KC/admin/realms/$REALM/users"
}
# set_budget <тело JSON> — атрибут realm с дневным бюджетом кодов (поверх остальных атрибутов)
set_budget() {
  printf '%s' "$1" > "$WORK/budget.json"
  put_realm_attributes "$KC/admin/realms/$REALM" "$MASTER" "$WORK/budget.json"
}
cleanup() {
  set_budget "$BUDGET_DEFAULT" > /dev/null 2>&1
  remove_user "$PERSON_A"; remove_user "$PERSON_B"; remove_user "$PERSON_C"; remove_user "$PERSON_D"
  rm -rf "$WORK"
}
trap cleanup EXIT

# login_as <jar> <логин> <User-Agent> — вход «с устройства»: callback сервиса — с User-Agent и адресом клиента; печатает, куда вернул браузер
login_as() {
  local url
  : > "$1"
  url=$(login_until_done "$1" /account/ "$2" "$PASSWORD") || { echo "$url"; return; }
  curl -s -o /dev/null -D "$WORK/h" -A "$3" -H "X-Forwarded-For: $FORWARDED_IP" -b "$1" -c "$1" "$url"
  header "$WORK/h" location
}

# mails <почта> — сколько писем «Вход с нового устройства» пришло на адрес
mails() {
  curl -s "$MAILPIT/api/v1/search?query=to:$1" | python3 -c '
import json,sys
print(sum(1 for m in json.load(sys.stdin)["messages"] if m["Subject"] == sys.argv[1]))' "${2:-$SUBJECT}"
}
# wait_mails <почта> <сколько> — ждём (до 15 с), пока писем не станет столько
wait_mails() {
  local i
  for i in $(seq 1 15); do
    [ "$(mails "$1")" -ge "$2" ] && return 0
    sleep 1
  done
  return 1
}
# wait_mails_subject <почта> <тема> <сколько> — ждём (до 15 с) письма с темой
wait_mails_subject() {
  local i
  for i in $(seq 1 15); do
    [ "$(mails "$1" "$2")" -ge "$3" ] && return 0
    sleep 1
  done
  return 1
}
# mail_text_of <почта> <тема> — текст (в одну строку) последнего письма с темой
mail_text_of() {
  curl -s "$MAILPIT/api/v1/search?query=to:$1" | python3 -c '
import json,sys,urllib.request
found = [m for m in json.load(sys.stdin)["messages"] if m["Subject"] == sys.argv[3]]
if found:
    print(" ".join(json.load(urllib.request.urlopen(sys.argv[2] + "/api/v1/message/" + found[0]["ID"]))["Text"].split()))' "$1" "$MAILPIT" "$2"
}
# mail_text <почта> — текст (в одну строку) последнего письма «Вход с нового устройства»
mail_text() {
  curl -s "$MAILPIT/api/v1/search?query=to:$1" | python3 -c '
import json,sys,urllib.request
found = [m for m in json.load(sys.stdin)["messages"] if m["Subject"] == sys.argv[3]]
if found:
    print(" ".join(json.load(urllib.request.urlopen(sys.argv[2] + "/api/v1/message/" + found[0]["ID"]))["Text"].split()))' "$1" "$MAILPIT" "$SUBJECT"
}
# notice_sms <номер> — сколько SMS-уведомлений о новом устройстве ушло на номер (в заглушке телефонии)
notice_sms() {
  curl -s "$PHONE_STUB/messages?to=$1" | python3 -c 'import json,sys; print(sum(1 for m in json.load(sys.stdin) if m["kind"] == "sms" and "нового устройства" in m.get("text", "")))'
}
sms_text() {
  curl -s "$PHONE_STUB/messages?to=$1" | python3 -c 'import json,sys; m=[x for x in json.load(sys.stdin) if "нового устройства" in x.get("text", "")]; print(m[-1]["text"] if m else "")'
}
# метрика сервиса: auth_new_device_notices_total{result="…"}
metric() { curl -s "$METRICS/metrics" | grep "^auth_new_device_notices_total{.*result=\"$1\"" | awk '{ s += $2 } END { printf "%d\n", s }'; }
# newdev <jar> — включено ли уведомление у человека (GET /me/notifications)
newdev() { curl -s -b "$1" "$API/me/notifications" | python3 -c 'import json,sys; print(json.load(sys.stdin)["result"]["newDevice"])'; }
# put_notices <jar> <тело> — PUT /me/notifications; печатает HTTP-код и код ошибки (если есть)
put_notices() {
  curl -s -o "$WORK/r.json" -w '%{http_code}' -b "$1" -X PUT -H 'Content-Type: application/json' --data-raw "$2" "$API/me/notifications"
  printf ' '
  python3 -c '
import json,sys
d=json.load(open(sys.argv[1]))
print(d["error"]["messages"][0]["code"] if d.get("error") else "ok")' "$WORK/r.json"
}
# quiet — пауза: фоновая проверка входа и письмо успевают дойти (письмо идёт в фоне, после ответа входа)
quiet() { sleep 4; }

echo "0. Подготовка"
remove_user "$PERSON_A"; remove_user "$PERSON_B"; remove_user "$PERSON_C"; remove_user "$PERSON_D"
set_budget "$BUDGET_DEFAULT" > /dev/null
check "A (номер и подтверждённая почта) заведён" "$(create_user "$PERSON_A" "$EMAIL_A" "$PERSON_A")" 201
check "B (только номер) заведён" "$(create_user "$PERSON_B" - "$PERSON_B")" 201
check "C (ни номера, ни почты) заведён" "$(create_user "$PERSON_C" - -)" 201
check "без входа настройка недоступна — 401" "$(curl -s -o /dev/null -w '%{http_code}' "$API/me/notifications")" 401
BEFORE_SENT=$(metric sent)

echo "1. Первый вход человека — не «новое устройство»"
check "A входит с Mac (Chrome)" "$(login_as "$WORK/a-mac" "$PERSON_A" "$MAC_CHROME")" /account/
quiet
check "письма нет" "$(mails "$EMAIL_A")" 0
check "по умолчанию уведомление включено" "$(newdev "$WORK/a-mac")" True

echo "2. Вход с нового устройства — письмо"
START=$(date +%s)
check "A входит с iPhone (Safari)" "$(login_as "$WORK/a-iphone" "$PERSON_A" "$IPHONE_SAFARI")" /account/
LOGIN_SECONDS=$(( $(date +%s) - START ))
check "письмо пришло" "$(wait_mails "$EMAIL_A" 1 && echo да)" да
TEXT=$(mail_text "$EMAIL_A")
check "в письме — устройство" "$(echo "$TEXT" | grep -c -F 'Устройство: Safari · iPhone')" 1
check "в письме — когда" "$(echo "$TEXT" | grep -c -E 'Когда: [0-9]+ [а-я]+ 20[0-9]{2}, [0-9]{2}:[0-9]{2}')" 1
check "в письме — сеть: подсеть со скрытыми частями" "$(echo "$TEXT" | grep -c -E 'Сеть: [0-9a-f.:]*\*')" 1
check "в письме нет точного IP (ни переданного, ни любого адреса из четырёх чисел)" \
  "$(echo "$TEXT" | grep -c -E -e "$FORWARDED_IP" -e '[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,3}')" 0
check "в письме нет номера и логина человека" "$(echo "$TEXT" | grep -c -F -e "$PERSON_A")" 0
check "в письме — ссылка на «Устройства» кабинета" "$(echo "$TEXT" | grep -c -F "$API/account/devices")" 1
check "в письме — «если это не вы»: завершить сессию и сменить пароль" "$(echo "$TEXT" | grep -c -F 'завершите эту сессию и смените пароль')" 1
check "вход не ждал письма (быстрее 5 с)" "$([ "$LOGIN_SECONDS" -lt 5 ] && echo да)" да

echo "3. Повторно на то же устройство не пишем"
login_as "$WORK/a-iphone2" "$PERSON_A" "$IPHONE_SAFARI" > /dev/null
login_as "$WORK/a-mac2" "$PERSON_A" "$MAC_CHROME_NEWER" > /dev/null
quiet
check "тот же iPhone и тот же Mac с новой версией Chrome — писем не прибавилось" "$(mails "$EMAIL_A")" 1

echo "4. Человек выключает уведомление в кабинете"
login_as "$WORK/a-cab" "$PERSON_A" "$MAC_CHROME" > /dev/null
check "PUT без значения — 400 value.is.required" "$(put_notices "$WORK/a-cab" "$NOTICES_EMPTY")" "400 value.is.required"
check "выключили — 200" "$(put_notices "$WORK/a-cab" "$NOTICES_OFF")" "200 ok"
check "настройка сохранилась" "$(newdev "$WORK/a-cab")" False
check "выключение подтверждено письмом человеку (на почту A)" "$(wait_mails_subject "$EMAIL_A" "$SUBJECT_OFF" 1 && echo да)" да
check "в нём: уведомления выключены, смените пароль и включите обратно" \
  "$(mail_text_of "$EMAIL_A" "$SUBJECT_OFF" | grep -c -F 'смените пароль и включите уведомления обратно')" 1
login_as "$WORK/a-win" "$PERSON_A" "$WINDOWS_EDGE" > /dev/null
quiet
check "вход с нового устройства (Edge · Windows) — письма нет" "$(mails "$EMAIL_A")" 1
check "метрика disabled_by_user выросла" "$([ "$(metric disabled_by_user)" -ge 1 ] && echo да)" да
check "включили обратно — 200" "$(put_notices "$WORK/a-cab" "$NOTICES_ON")" "200 ok"
check "настройка включена" "$(newdev "$WORK/a-cab")" True
login_as "$WORK/a-linux" "$PERSON_A" "$LINUX_FIREFOX" > /dev/null
check "вход с ещё одного нового устройства (Firefox · Linux) — письмо снова приходит" "$(wait_mails "$EMAIL_A" 2 && echo да)" да

echo "4а. «Дремлющий» аккаунт: создан давно, входов в окне устройств нет — первый же вход с письмом"
OLD_MS=$(python3 -c 'import time; print(int((time.time() - 400 * 86400) * 1000))')
python3 -c 'import json,sys
print(json.dumps({"username": sys.argv[1], "email": sys.argv[2], "emailVerified": True, "enabled": True, "createdTimestamp": int(sys.argv[3]),
  "attributes": {"active_mode": ["customer"]}, "credentials": [{"type": "password", "value": sys.argv[4], "temporary": False}]}))' \
  "$PERSON_D" "$EMAIL_D" "$OLD_MS" "$PASSWORD" | admin_api -o /dev/null -d @- "$KC/admin/realms/$REALM/users"
AGE_DAYS=$(admin_api "$KC/admin/realms/$REALM/users?username=$PERSON_D&exact=true" | python3 -c 'import json,sys,time; u=json.load(sys.stdin)[0]; print(int((time.time() - u["createdTimestamp"] / 1000) / 86400))')
if [ "$AGE_DAYS" -ge 300 ]; then
  check "D: первый вход на аккаунте возрастом больше года — письмо приходит" "$(login_as "$WORK/d-mac" "$PERSON_D" "$MAC_CHROME")" /account/
  check "письмо дремлющему аккаунту пришло" "$(wait_mails "$EMAIL_D" 1 && echo да)" да
else
  echo "  (пропущено: Keycloak не принял createdTimestamp при создании пользователя; случай покрыт интеграционным тестом сервиса)"
fi

echo "5. Не больше 5 писем в сутки человеку"
login_as "$WORK/a-android" "$PERSON_A" "$ANDROID_CHROME" > /dev/null
login_as "$WORK/a-ipad" "$PERSON_A" "$IPAD_SAFARI" > /dev/null
check "всего 4 письма (до лимита)" "$(wait_mails "$EMAIL_A" 4 && echo да)" да
login_as "$WORK/a-yandex" "$PERSON_A" "$WINDOWS_YANDEX" > /dev/null
check "5-е письмо приходит" "$(wait_mails "$EMAIL_A" 5 && echo да)" да
login_as "$WORK/a-opera" "$PERSON_A" "$LINUX_OPERA" > /dev/null
quiet
check "6-й новый браузер — писем всё ещё 5 (лимит)" "$(mails "$EMAIL_A")" 5
check "метрика throttled выросла" "$([ "$(metric throttled)" -ge 1 ] && echo да)" да

echo "6. Нет подтверждённой почты: SMS — только в крайнем случае"
set_budget "$BUDGET_TINY" > /dev/null
SMS_BASE=$(notice_sms "$PERSON_B")   # заглушка телефонии помнит SMS прошлых прогонов
check "B входит с Mac (первый вход)" "$(login_as "$WORK/b-mac" "$PERSON_B" "$MAC_CHROME")" /account/
check "B входит с iPhone при исчерпанном бюджете SMS" "$(login_as "$WORK/b-iphone" "$PERSON_B" "$IPHONE_SAFARI")" /account/
quiet
check "бюджет SMS исчерпан — SMS-уведомления нет" "$(( $(notice_sms "$PERSON_B") - SMS_BASE ))" 0
check "писем нет (почты нет)" "$(curl -s "$MAILPIT/api/v1/search?query=to:$PERSON_B" | python3 -c 'import json,sys; print(len(json.load(sys.stdin)["messages"]))')" 0
set_budget "$BUDGET_DEFAULT" > /dev/null
check "B входит с Firefox, бюджет есть" "$(login_as "$WORK/b-linux" "$PERSON_B" "$LINUX_FIREFOX")" /account/
check "SMS-уведомление ушло (до ~15 с)" "$(for _ in $(seq 1 15); do [ "$(( $(notice_sms "$PERSON_B") - SMS_BASE ))" -ge 1 ] && { echo да; break; }; sleep 1; done)" да
SMS=$(sms_text "$PERSON_B")
check "в SMS — устройство и ссылка на «Устройства»" "$(echo "$SMS" | grep -c -F -e 'Firefox · Linux' | tr -d ' ')$(echo "$SMS" | grep -c -F "$API/account/devices")" 11
check "в SMS нет точного IP и номера" "$(echo "$SMS" | grep -c -E -e "$FORWARDED_IP" -e "$PERSON_B" -e '[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,3}')" 0
check "C без почты и номера: вход" "$(login_as "$WORK/c-mac" "$PERSON_C" "$MAC_CHROME")" /account/
check "C с нового устройства — вход состоялся" "$(login_as "$WORK/c-iphone" "$PERSON_C" "$IPHONE_SAFARI")" /account/
quiet
check "метрика no_channel выросла (C: некуда писать)" "$([ "$(metric no_channel)" -ge 1 ] && echo да)" да
check "в «Устройствах» C — оба входа" \
  "$(curl -s -b "$WORK/c-mac" "$API/security/sessions" | python3 -c 'import json,sys; print(sorted(s["deviceLabel"] for s in json.load(sys.stdin)["result"]["items"]))')" \
  "['Chrome · macOS', 'Safari · iPhone']"

echo "7. Метрики и журнал сервиса"
check "метрика sent выросла (письма и SMS)" "$([ "$(metric sent)" -ge $((BEFORE_SENT + 6)) ] && echo да)" да
M=$(curl -s "$METRICS/metrics")
check "в метриках нет почты, номеров и IP" "$(echo "$M" | grep -c -F -e "$EMAIL_A" -e "$PERSON_A" -e "$PERSON_B" -e "$FORWARDED_IP")" 0
LOGS=$(dc logs --no-color auth-service 2> /dev/null)
check "в журнале сервиса нет почты, номеров и переданного IP" "$(echo "$LOGS" | grep -c -F -e "$EMAIL_A" -e "$PERSON_A" -e "$PERSON_B" -e "$FORWARDED_IP")" 0

summary
