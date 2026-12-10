#!/usr/bin/env bash
# Проверка 18.2 (ADR 0038): Госуслуги (ЕСИА) настраиваются из админки — мнемоника, среда, сервис подписи (адрес и токен), хэш сертификата — с проверкой подключения перед включением.
# На настоящем Keycloak с плагином platform-external-login и сервисом подписи стенда (infra/esia-signer-stub, настоящая ГОСТ-подпись CMS): права и узкая роль; провайдер создаётся выключенным;
# токен не в ответах, Admin API, экспорте realm, журнале и логах; проверка видит каждую поломку (нет токена, не тот хэш, нет сертификата, сертификат просрочен, чужая подпись, мусор, ошибка);
# включить можно только после проверки или явным обходом (он — в журнал и в лог плагина); правка полей сбрасывает проверку; опасные адреса и смена хоста без нового токена отклоняются;
# провайдер, созданный плагином, работает при настоящем входе через заглушку Госуслуг. В конце провайдер и заглушки возвращаются к виду песочницы.
# Не проверяет: что настоящий ЕСИА принимает мнемонику и подпись (нужен допуск к тестовой среде ЕСИА) — см. docs/external-login.md.
# Запуск: стенд поднят (docker compose up -d --build --wait), затем
#   scripts/keycloak/check-esia-admin.sh
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
STUB="${STUB:-http://localhost:${IDP_STUB_PORT:-8190}}"
SIGNER_LOCAL="http://localhost:${ESIA_SIGNER_STUB_PORT:-8191}"   # с машины проверки
SIGNER="http://esia-signer-stub:8191"                            # из Keycloak (внутри сети Docker)
REALM=sandbox
PLUGIN="$KC/realms/$REALM/platform-external-login/providers"
ADMIN_PHONE=1234567890
MANAGER_PHONE=0987654321
SIGNER_TOKEN="${ESIA_SIGNER_STUB_TOKEN:-sandbox-signer-token-0123456789}"
WRONG_TOKEN=wrong-signer-token-9876543210
PERSON_LOGIN=esia-1000000102   # человек «unverified» заглушки Госуслуг: логин esia-<oid>
STUB_HASH=$(printf 'AB%.0s' $(seq 1 32))  # хэш, который заглушка Госуслуг ждёт на время проверки входа

# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"
cd "$ROOT" || exit 1

[ "$(curl -s -o /dev/null -w '%{http_code}' "$STUB/health")" = 200 ] || { echo "Заглушка не отвечает на $STUB/health (docker compose up -d idp-stub)"; exit 1; }
SIGNER_HASH=$(curl -s "$SIGNER_LOCAL/certificate-hash")
[ ${#SIGNER_HASH} = 64 ] || { echo "Сервис подписи стенда не отвечает на $SIGNER_LOCAL (docker compose up -d --build esia-signer-stub)"; exit 1; }
MASTER=$(master_token)

kc_admin() { curl -s -H "Authorization: Bearer $(master_token)" -H 'Content-Type: application/json' "$@"; }
# jb <поле=значение…> [поле:=true|false…] — тело JSON (так обходим раскрытие фигурных скобок bash 3.2 в "$(…)")
jb() {
  python3 -c '
import json,sys
d={}
for a in sys.argv[1:]:
    if ":=" in a:
        k,v=a.split(":=",1); d[k]=(v=="true")
    else:
        k,v=a.split("=",1); d[k]=v
print(json.dumps(d))' "$@"
}
api() {
  curl -s -o "$WORK/r.json" -w '%{http_code}' -b "$1" -X "$2" -H 'Content-Type: application/json' ${4:+-d "$4"} "$API$3"
  printf ' '
  python3 -c '
import json,sys
try: d=json.load(open(sys.argv[1]))
except Exception: print("—"); sys.exit()
print(d["error"]["messages"][0]["code"] if d.get("error") else json.dumps(d["result"], ensure_ascii=False, sort_keys=True))' "$WORK/r.json"
}
# esia <python-выражение над e> — Госуслуги из GET /auth/admin/external-login
esia() { curl -s -b "$ADMIN" "$API/auth/admin/external-login" | python3 -c "import json,sys; e=[p for p in json.load(sys.stdin)['result'] if p['alias']=='esia'][0]; print($1)"; }
# idp <python-выражение над p> — провайдер esia из Admin API Keycloak (пусто — нет)
idp() { kc_admin "$KC/admin/realms/$REALM/identity-provider/instances/esia" | python3 -c "
import json,sys
raw=sys.stdin.read()
try: p=json.loads(raw)
except Exception: print('ответ не JSON: ' + raw[:80]); sys.exit()
print($1 if p.get('alias') else '')"; }
# jq_py <python-выражение над r> — разбор result последнего ответа ($WORK/r.json)
jq_py() { python3 -c "import json; r=json.load(open('$WORK/r.json'))['result']; print($1)"; }
leaks() { grep -c -e "$SIGNER_TOKEN" -e "$WRONG_TOKEN" "$WORK/r.json"; }
user_id() { kc_admin "$KC/admin/realms/$REALM/users?username=$1&exact=true" | python3 -c 'import json,sys; u=json.load(sys.stdin); print(u[0]["id"] if u else "")'; }
remove_person() { local id; id=$(user_id "$PERSON_LOGIN"); [ -z "$id" ] || kc_admin -X DELETE -o /dev/null "$KC/admin/realms/$REALM/users/$id"; }
mode() { curl -s -o /dev/null -X PUT -d "$1" "$SIGNER_LOCAL/mode"; }
fresh_admin() { login "$ADMIN" "/admin/&reauth=true" "$ADMIN_PHONE" > /dev/null; }

# Путь браузера через заглушку Госуслуг: страница входа → кнопка → «войти как» → назад через Keycloak.
ext_login() {
  local jar=$1 h="$WORK/h" page="$WORK/page.html" url
  curl -s -o /dev/null -D "$h" -b "$jar" -c "$jar" "$API/auth/login?return_to=/me/"
  curl -s -o "$page" -D "$h" -b "$jar" -c "$jar" "$(header "$h" location)"
  url=$(kc "$page" "next((p['loginUrl'] for p in c['social']['providers'] if p['alias'] == 'esia'), '')")
  if [ -z "$url" ]; then
    [ "$(kc_page "$page")" = login.ftl ] && echo "нет кнопки esia" || echo "страница входа не открылась: $(kc_page "$page")"
    return
  fi
  curl -s -o /dev/null -D "$h" -b "$jar" -c "$jar" "$KC$url"
  url=$(header "$h" location)
  curl -s -o "$WORK/stub.html" "$url"
  echo "$url"
}
ext_pick() {
  local jar=$1 link
  link=$(grep -o "data-key=\"$2\" href=\"[^\"]*\"" "$WORK/stub.html" | sed 's/.*href="//; s/"$//; s/&amp;/\&/g')
  [ -n "$link" ] || { echo "на странице заглушки нет «$2»"; return; }
  ext_follow "$jar" "$STUB$link"
}
ext_follow() {
  local jar=$1 url=$2 h="$WORK/h" page="$WORK/page.html" i template
  for i in $(seq 1 10); do
    case "$url" in /*) url="$KC$url" ;; esac
    if [[ "$url" == "$API/auth/callback"* ]]; then
      curl -s -o /dev/null -D "$h" -b "$jar" -c "$jar" "$url"
      echo "→ $(header "$h" location)"
      return
    fi
    curl -s -o "$page" -D "$h" -b "$jar" -c "$jar" "$url"
    url=$(header "$h" location)
    if [ -z "$url" ]; then
      template=$(kc_page "$page")
      echo "страница ${template:-без kcContext}"
      return
    fi
  done
  echo "слишком много редиректов"
}
esia_login() {
  local jar="$WORK/esia-jar"; : > "$jar"
  local first; first=$(ext_login "$jar")
  case "$first" in "нет кнопки esia"|"страница входа не открылась"*) echo "$first"; return ;; esac
  ext_pick "$jar" unverified
}

restore() {
  local failed=0
  mode ok
  remove_person
  "$ROOT/scripts/project/enable-external-login.py" "$REALM" --stub --esia > /dev/null 2>&1 || failed=1
  env -u ESIA_CERTIFICATE_HASH docker compose --project-directory "$ROOT" up -d --no-build --force-recreate --wait idp-stub > /dev/null 2>&1 || failed=1
  # Провайдер — как у песочницы: включён, значения заглушки, без токена и без следов плагина (проверка, среда).
  [ "$(idp '(p["enabled"], p["config"].get("clientId"), p["config"].get("certificateHash"), p["config"].get("signerUrl"), p["config"].get("clientSecret"), p["config"].get("platform.esiaCheckedAt"), p["config"].get("platform.esiaEnvironment"))')" \
    = "(True, 'SANDBOX', 'sandbox-certificate-hash', 'http://idp-stub:8190/sign', None, None, None)" ] || failed=1
  rm -rf "$WORK"
  [ "$failed" = 0 ] || { echo "ВНИМАНИЕ: стенд не возвращён к виду песочницы (провайдер Госуслуг или заглушка): следующие проверки могут упасть из-за этого"; exit 1; }
}
trap restore EXIT

require_service
remove_person # хвосты прошлого прогона
mode ok
LOG_SINCE=$(date -u +%Y-%m-%dT%H:%M:%SZ)
ADMIN="$WORK/admin"; : > "$ADMIN"
MANAGER="$WORK/manager"; : > "$MANAGER"
ANON="$WORK/anon"; : > "$ANON"
fresh_admin
login "$MANAGER" /admin/ "$MANAGER_PHONE" > /dev/null

echo "1. Права"
check "плагин: без токена — 401" "$(curl -s -o /dev/null -w '%{http_code}' "$PLUGIN/esia")" 401
check "плагин: токеном мастер-админки (другой realm) — 401" "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $MASTER" "$PLUGIN/esia")" 401
check "менеджеру — нет (сохранить)" "$(api "$MANAGER" PUT /auth/admin/external-login/esia "$(jb enabled:=false)" | cut -d' ' -f1)" 403
check "менеджеру — нет (проверка)" "$(api "$MANAGER" POST /auth/admin/external-login/esia/check | cut -d' ' -f1)" 403
check "без входа — 401" "$(api "$ANON" POST /auth/admin/external-login/esia/check | cut -d' ' -f1)" 401

echo "2. Создание с нуля: выключено, токена нигде нет"
fresh_admin
kc_admin -X DELETE -o /dev/null "$KC/admin/realms/$REALM/identity-provider/instances/esia"
check "Госуслуг нет: не настроены" "$(esia '(e["configured"], e["enabled"], e["signerTokenSet"])')" "(False, False, False)"
check "пустое сохранение — 400" "$(api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb enabled:=false)" | cut -d' ' -f1-2)" "400 externalLogin.invalid"
BODY=$(jb clientId=" MYSYS " signerUrl="$SIGNER/sign" signerToken="$SIGNER_TOKEN" certificateHash="$(echo "$SIGNER_HASH" | tr 'A-F' 'a-f')" environment=TEST)
check "создано выключенным: мнемоника, среда, адрес, токен задан, хэш прописными, проверки нет" \
  "$(api "$ADMIN" PUT /auth/admin/external-login/esia "$BODY" | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); r=json.loads(r); print(c, r["configured"], r["enabled"], r["clientId"], r["environment"], r["signerTokenSet"], r["certificateHash"]=="'"$SIGNER_HASH"'", r["checkedAt"])')" \
  "200 True False MYSYS test True True None"
check "ответ не содержит токена" "$(leaks)" 0
check "в Keycloak: сценарии входа из шаблона, почта подтверждена, провайдер выключен" \
  "$(idp '(p["firstBrokerLoginFlowAlias"], p["postBrokerLoginFlowAlias"], p["trustEmail"], p["enabled"], p["providerId"])')" \
  "('platform first external login', 'platform after external login', True, False, 'esia')"
check "в Keycloak: адреса ЕСИА — из окружения стенда (заглушка), а не из запроса" "$(idp 'p["config"].get("tokenUrl")')" "http://idp-stub:8190/esia/aas/oauth2/v3/te"
check "Admin API Keycloak маскирует токен" "$(idp 'p["config"].get("clientSecret")')" "**********"
check "экспорт realm не содержит токена" "$(kc_admin -X POST "$KC/admin/realms/$REALM/partial-export?exportClients=false" | grep -c "$SIGNER_TOKEN")" 0
check "включить без проверки нельзя — 400" "$(api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb enabled:=true)" | cut -d' ' -f1-2)" "400 externalLogin.invalid"

echo "3. Проверка подключения и включение"
fresh_admin
check "сервис подписи ГОСТ: все три шага прошли, проверка запомнена" \
  "$(api "$ADMIN" POST /auth/admin/external-login/esia/check | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); r=json.loads(r); print(c, r["ok"], [s["id"]+":"+s["status"] for s in r["steps"]], bool(r["checkedAt"]))')" \
  "200 True ['signer:ok', 'signature:ok', 'certificate:ok'] True"
check "ответ проверки не содержит токена" "$(leaks)" 0
check "в списке — «проверка пройдена» по текущим значениям" "$(esia 'bool(e["checkedAt"])')" True
check "список не содержит токена" "$(curl -s -b "$ADMIN" "$API/auth/admin/external-login" | grep -c -e "$SIGNER_TOKEN")" 0
check "включили (проверка пройдена) — 200" "$(api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb enabled:=true)" | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); print(c, json.loads(r)["enabled"])')" "200 True"

echo "4. Каждая поломка видна в проверке"
fresh_admin
fail_step() { api "$ADMIN" POST /auth/admin/external-login/esia/check > /dev/null; jq_py '(r["ok"], [s["id"]+":"+s["status"] for s in r["steps"] if s["status"]=="failed"], r["checkedAt"])'; }
fail_text() { jq_py '" | ".join(s["message"] for s in r["steps"] if s["status"]=="failed")'; }
check "хэш сертификата не тот — certificate, с настоящим хэшем в сообщении" \
  "$(api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb certificateHash="$(printf 'CD%.0s' $(seq 1 32))")" > /dev/null; api "$ADMIN" POST /auth/admin/external-login/esia/check | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); r=json.loads(r); f=[s for s in r["steps"] if s["status"]=="failed"]; print(r["ok"], f[0]["id"], "'"$SIGNER_HASH"'" in f[0]["message"])')" "False certificate True"
api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb certificateHash="$SIGNER_HASH")" > /dev/null
check "хэш возвращён — снова проходит" "$(fail_step)" "(True, [], '$(jq_py 'r["checkedAt"]')')"
for row in "nocert signature нет сертификата" "wrongtext signature не сходится с нашим текстом" "garbage signature не подпись CMS" "error signer недоступен или ответил"; do
  name=${row%% *}; rest=${row#* }; step=${rest%% *}; text=${rest#* }
  mode "$name"
  check "режим «${name}»: провалился шаг ${step}, предыдущая проверка сброшена, в сообщении «${text}»" \
    "$(fail_step) $(esia 'bool(e["checkedAt"])') $(fail_text | grep -c "${text}")" "(False, ['${step}:failed'], None) False 1"
  api "$ADMIN" POST /auth/admin/external-login/esia/check > /dev/null
done
# Просроченный сертификат: его хэш — другой, поэтому в форму вводим именно его, чтобы шаг «certificate» упал из-за срока, а не из-за хэша.
EXPIRED_HASH=$(curl -s "$SIGNER_LOCAL/certificate-hash?mode=expired")
mode expired
api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb certificateHash="$EXPIRED_HASH")" > /dev/null
check "режим «expired»: хэш введён верный, шаг certificate падает именно из-за срока" "$(fail_step) $(fail_text | grep -c 'срок')" "(False, ['certificate:failed'], None) 1"
mode ok
api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb certificateHash="$SIGNER_HASH")" > /dev/null
api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb signerToken="$WRONG_TOKEN")" > /dev/null
check "ответ на смену токена не содержит токенов" "$(leaks)" 0
check "неверный токен — «не принял токен», проверка не запомнена" \
  "$(api "$ADMIN" POST /auth/admin/external-login/esia/check | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); r=json.loads(r); print(r["ok"], [s["message"] for s in r["steps"] if s["status"]=="failed"], r["checkedAt"])')" \
  "False ['Сервис подписи не принял токен.'] None"
api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb signerToken="$SIGNER_TOKEN")" > /dev/null
check "верный токен возвращён — проверка проходит" "$(api "$ADMIN" POST /auth/admin/external-login/esia/check | cut -d' ' -f1 )" 200
check "и она пройдена" "$(esia 'bool(e["checkedAt"])')" True
check "сервис подписи не отдаёт подпись без токена (контроль стенда)" "$(curl -s -o /dev/null -w '%{http_code}' -d x "$SIGNER_LOCAL/sign")" 401

echo "5. Правка сбрасывает проверку; включить без неё — только явным обходом"
fresh_admin
check "правка среды: проверка устарела, включённый вход остался включённым" \
  "$(api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb environment=prod)" | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); r=json.loads(r); print(c, r["environment"], r["enabled"], r["checkedAt"])')" "200 prod True None"
check "выключили" "$(api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb enabled:=false)" | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); print(c, json.loads(r)["enabled"])')" "200 False"
check "включить заново без проверки — 400" "$(api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb enabled:=true)" | cut -d' ' -f1-2)" "400 externalLogin.invalid"
check "включить с явным обходом — 200, проверки по-прежнему нет" "$(api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb enabled:=true skipCheck:=true)" | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); r=json.loads(r); print(c, r["enabled"], r["checkedAt"])')" "200 True None"
check "в журнале Keycloak: включение без проверки — предупреждением" \
  "$(docker compose --project-directory "$ROOT" logs --no-color --since "$LOG_SINCE" keycloak 2>&1 | grep -c 'БЕЗ проверки подключения')" 1

echo "6. Адреса сервиса подписи и токен"
fresh_admin
reject_put() { api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb signerUrl="$1")" | cut -d' ' -f1-2; }
check "адрес метаданных облака — отказ" "$(reject_put http://169.254.169.254/latest/meta-data)" "400 externalLogin.invalid"
check "localhost — отказ" "$(reject_put http://localhost/sign)" "400 externalLogin.invalid"
check "localhost с точкой на конце — отказ" "$(reject_put https://localhost./sign)" "400 externalLogin.invalid"
check "loopback — отказ" "$(reject_put http://127.0.0.1:8080/sign)" "400 externalLogin.invalid"
check "loopback IPv6 — отказ" "$(reject_put 'http://[::1]/sign')" "400 externalLogin.invalid"
check "link-local IPv6 — отказ" "$(reject_put 'http://[fe80::1]/sign')" "400 externalLogin.invalid"
check "общий адрес провайдеров 100.64/10 — отказ" "$(reject_put http://100.64.0.1/sign)" "400 externalLogin.invalid"
check "частный IP вне списка оператора — отказ (список сужает любые адреса)" "$(reject_put http://10.0.0.5/sign)" "400 externalLogin.invalid"
check "десятичная запись IP (2130706433) — отказ" "$(reject_put http://2130706433/sign)" "400 externalLogin.invalid"
check "имя без точки не из списка оператора (http://metadata) — отказ" "$(reject_put http://metadata/sign)" "400 externalLogin.invalid"
check "публичный адрес по http — отказ" "$(reject_put http://signer.example.com/sign)" "400 externalLogin.invalid"
check "хост не из списка оператора (https) — отказ" "$(reject_put https://signer.example.com/sign)" "400 externalLogin.invalid"
check "логин в адресе — отказ до плагина" "$(reject_put https://user:pass@signer.example.com/sign)" "400 invalid.format"
check "параметры в адресе — отказ до плагина" "$(reject_put 'https://signer.example.com/sign?key=1')" "400 invalid.format"
check "после отказов адрес прежний" "$(esia 'e["signerUrl"]')" "$SIGNER/sign"
check "смена хоста при заданном токене без нового — отказ" "$(api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb signerUrl=http://idp-stub:8190/sign)" | cut -d' ' -f1-2)" "400 externalLogin.invalid"
check "токен вместе с «удалить токен» — отказ до плагина" "$(api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb signerToken="$SIGNER_TOKEN" removeSignerToken:=true)" | cut -d' ' -f1-2)" "400 invalid.format"
check "смена хоста с удалением прежнего токена — можно, токен удалён" \
  "$(api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb signerUrl=http://idp-stub:8190/sign removeSignerToken:=true)" | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); r=json.loads(r); print(c, r["signerUrl"], r["signerTokenSet"])')" "200 http://idp-stub:8190/sign False"

echo "7. Вход через Госуслуги у провайдера, созданного плагином"
fresh_admin
# Заглушка Госуслуг ждёт свой хэш и подписывает своей схемой: на время проверки она получает хэш в нужном виде, а плагин — её адрес подписи.
ESIA_CERTIFICATE_HASH=$STUB_HASH docker compose --project-directory "$ROOT" up -d --no-build --force-recreate --wait idp-stub > /dev/null 2>&1
# Заглушка знает мнемонику SANDBOX, свой хэш и свой сервис подписи (idp-stub/sign): плагину — те же значения.
api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb clientId=SANDBOX signerUrl=http://idp-stub:8190/sign removeSignerToken:=true certificateHash="$STUB_HASH" enabled:=true skipCheck:=true)" > /dev/null
remove_person
check "кнопка «Госуслуги» на экране входа, вход проходит → /me/" "$(esia_login)" "→ /me/"
check "человек создан и привязан к esia" \
  "$(kc_admin "$KC/admin/realms/$REALM/users/$(user_id "$PERSON_LOGIN")/federated-identity" | python3 -c 'import json,sys; print(sorted(l["identityProvider"] for l in json.load(sys.stdin)))')" "['esia']"
api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb enabled:=false)" > /dev/null
check "выключили — кнопки на экране входа нет" "$(esia_login)" "нет кнопки esia"
api "$ADMIN" PUT /auth/admin/external-login/esia "$(jb enabled:=true skipCheck:=true)" > /dev/null
check "включили — тот же человек входит по прежней привязке" "$(esia_login)" "→ /me/"

echo "8. Журнал и логи: токена нет"
fresh_admin
check "изменения и проверки Госуслуг — в журнале" \
  "$(curl -s -b "$ADMIN" "$API/auth/admin/audit?pageSize=50" | python3 -c '
import json,sys
mine=[i for i in json.load(sys.stdin)["result"]["items"] if i["objectName"]=="esia"]
actions=sorted(set(i["action"] for i in mine))
recent=[i for i in mine if i["occurredAt"] >= "'"$LOG_SINCE"'"]
print(len(recent) >= 8, actions, all(bool(i["actorId"]) for i in recent[:3]))')" \
  "True ['ProjectExternalLoginChanged', 'ProjectExternalLoginChecked'] True"
check "в записях журнала нет токенов сервиса подписи" "$(curl -s -b "$ADMIN" "$API/auth/admin/audit?pageSize=50" | grep -c -e "$SIGNER_TOKEN" -e "$WRONG_TOKEN")" 0
check "в журнале есть обход проверки (withoutCheck)" \
  "$(curl -s -b "$ADMIN" "$API/auth/admin/audit?pageSize=50" | python3 -c '
import json,sys
print(any(isinstance(i["changes"], dict) and i["changes"].get("withoutCheck") is True for i in json.load(sys.stdin)["result"]["items"] if i["objectName"]=="esia"))')" True
LOGS=$(docker compose --project-directory "$ROOT" logs --no-color --since "$LOG_SINCE" keycloak auth-service esia-signer-stub 2>&1)
check "в логах Keycloak, сервиса и сервиса подписи нет неверного токена" "$(printf '%s' "$LOGS" | grep -c -e "$WRONG_TOKEN")" 0
check "в логах Keycloak и сервиса нет рабочего токена" "$(docker compose --project-directory "$ROOT" logs --no-color --since "$LOG_SINCE" keycloak auth-service 2>&1 | grep -c -e "$SIGNER_TOKEN")" 0
check "плагин пишет в журнал Keycloak, что изменено и проверено (без значений)" \
  "$(for what in 'создан' 'проверка подключения пройдена' 'проверка подключения не пройдена' 'БЕЗ проверки подключения'; do [ "$(printf '%s' "$LOGS" | grep 'Внешний вход esia в «sandbox»' | grep -c "$what")" -ge 1 ] && printf 'да ' || printf 'нет '; done)" "да да да да "

summary
