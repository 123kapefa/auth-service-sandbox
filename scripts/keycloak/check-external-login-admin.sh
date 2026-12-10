#!/usr/bin/env bash
# Проверка 18.1 (ADR 0037): внешний вход (Яндекс ID) настраивается из админки — Client ID, секрет только на запись, включить и выключить — без доступа к серверу.
# Что проверяется на настоящем Keycloak с плагином platform-external-login и заглушкой Яндекса: настраивать может только админ проекта и только со свежим входом
# (step-up: без него 401, после повторного входа — работает); служебной учётке сервиса — узкая роль, а не общие права на провайдеров; секрет не возвращается ни одним ответом
# (в списке — «задан», последние 4 знака и дата), не попадает в журнал и в логи Keycloak и сервиса; смена секрета действует (с неверным вход у Яндекса не проходит); пустое поле — «не менять»;
# выключили — кнопки на экране входа нет, привязки людей остались, включили — вход снова работает; провайдер, которого нет, создаётся целиком (сценарии входа, адреса заглушки);
# опасные и неверные значения отклоняются. В конце провайдер возвращается к виду песочницы (заглушка), срок свежего входа — к пяти минутам.
# Срок «свежего» входа на время проверки — 2 минуты (StepUp__RecentMinutes через AUTH_STEP_UP_MINUTES): перед каждым разделом админ входит заново, раздел про свежий вход ждёт.
# Запуск: стенд поднят (docker compose up -d --build --wait), затем
#   scripts/keycloak/check-external-login-admin.sh
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
STUB="${STUB:-http://localhost:${IDP_STUB_PORT:-8190}}"
REALM=sandbox
PLUGIN="$KC/realms/$REALM/platform-external-login/providers"
STEP_UP_MINUTES=2
ADMIN_PHONE=1234567890
MANAGER_PHONE=0987654321
# Заглушка Яндекса ждёт именно эти значения (infra/idp-stub); «неверный» секрет — не они.
GOOD_ID=sandbox-yandex
GOOD_SECRET=sandbox-yandex-secret
WRONG_SECRET=wrong-secret-0123456789
PERSON_LOGIN=yandex-1130000003 # человек «nophone» заглушки: логин yandex-<id>
# Тела запросов — переменными: bash 3.2 (macOS) внутри "$(…)" раскрывает {"a":…,"b":…} с \" как фигурные скобки и шлёт запрос обломками.
BODY_WRONG="{\"clientSecret\":\"$WRONG_SECRET\"}"
BODY_GOOD_SECRET="{\"clientSecret\":\"$GOOD_SECRET\"}"
BODY_CLIENT_ID_ONLY="{\"clientId\":\"$GOOD_ID\"}"
BODY_CREATE="{\"clientId\":\"$GOOD_ID\",\"clientSecret\":\"$GOOD_SECRET\"}"
LONG_101=$(printf 'a%.0s' $(seq 1 101))
LONG_201=$(printf 'a%.0s' $(seq 1 201))
BODY_LONG_ID="{\"clientId\":\"$LONG_101\"}"
BODY_LONG_SECRET="{\"clientSecret\":\"$LONG_201\"}"

# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"
cd "$ROOT" || exit 1

[ "$(curl -s -o /dev/null -w '%{http_code}' "$STUB/health")" = 200 ] || { echo "Заглушка не отвечает на $STUB/health (docker compose up -d idp-stub)"; exit 1; }
MASTER=$(master_token)
# kc_admin <curl-аргументы> — Admin API мастер-админкой (токен живёт минуту, а проверка ждёт дольше — берём новый на каждый вызов)
kc_admin() { curl -s -H "Authorization: Bearer $(master_token)" -H 'Content-Type: application/json' "$@"; }
# api <jar> <метод> <путь> [тело] — печатает «<код> <код ошибки или result>»
api() {
  curl -s -o "$WORK/r.json" -w '%{http_code}' -b "$1" -X "$2" -H 'Content-Type: application/json' ${4:+-d "$4"} "$API$3"
  printf ' '
  python3 -c '
import json,sys
try: d=json.load(open(sys.argv[1]))
except Exception: print("—"); sys.exit()
print(d["error"]["messages"][0]["code"] if d.get("error") else json.dumps(d["result"], ensure_ascii=False, sort_keys=True))' "$WORK/r.json"
}
# jq_py <python-выражение над r> — разбор $WORK/r.json (ответ последнего api)
jq_py() { python3 -c "import json; r=json.load(open('$WORK/r.json')); print($1)"; }
# state <python-выражение над y> — состояние Яндекса из GET /auth/admin/external-login
state() { curl -s -b "$ADMIN" "$API/auth/admin/external-login" | python3 -c "import json,sys; y=json.load(sys.stdin)['result'][0]; print($1)"; }
# idp <python-выражение над p> — провайдер yandex из Admin API (пусто — нет)
idp() { kc_admin "$KC/admin/realms/$REALM/identity-provider/instances/yandex" | python3 -c "
import json,sys
raw=sys.stdin.read()
try: p=json.loads(raw)
except Exception: print('ответ не JSON: ' + raw[:80]); sys.exit()
print($1 if p.get('alias') else '')"; }
user_id() { kc_admin "$KC/admin/realms/$REALM/users?username=$1&exact=true" | python3 -c 'import json,sys; u=json.load(sys.stdin); print(u[0]["id"] if u else "")'; }
links() {
  local id; id=$(user_id "$1")
  [ -n "$id" ] || { echo "нет человека"; return; }
  kc_admin "$KC/admin/realms/$REALM/users/$id/federated-identity" | python3 -c 'import json,sys; print(" ".join(sorted(l["identityProvider"] for l in json.load(sys.stdin))))'
}
remove_person() { local id; id=$(user_id "$PERSON_LOGIN"); [ -z "$id" ] || kc_admin -X DELETE -o /dev/null "$KC/admin/realms/$REALM/users/$id"; }

# Путь браузера через заглушку Яндекса (как в check-external-login.sh): страница входа → кнопка → «войти как» → назад через Keycloak.
ext_login() {
  local jar=$1 h="$WORK/h" page="$WORK/page.html" url
  curl -s -o /dev/null -D "$h" -b "$jar" -c "$jar" "$API/auth/login?return_to=/me/"
  curl -s -o "$page" -D "$h" -b "$jar" -c "$jar" "$(header "$h" location)"
  url=$(kc "$page" "next((p['loginUrl'] for p in c['social']['providers'] if p['alias'] == 'yandex'), '')")
  if [ -z "$url" ]; then
    # «Нет кнопки» — только когда страница входа открылась (и на ней есть другой внешний вход); иначе это сбой страницы, а не выключенный провайдер.
    [ "$(kc_page "$page")" = login.ftl ] && [ -n "$(kc "$page" "next((p['loginUrl'] for p in c['social']['providers'] if p['alias'] == 'esia'), '')")" ] \
      && echo "нет кнопки yandex" || echo "страница входа не открылась: $(kc_page "$page")"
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
# yandex_login — полный вход через Яндекс новым браузером: «→ /me/» — вошли; иначе страница ошибки или «нет кнопки yandex»
yandex_login() {
  local jar="$WORK/yandex-jar"; : > "$jar"
  local first; first=$(ext_login "$jar")
  case "$first" in "нет кнопки yandex"|"страница входа не открылась"*) echo "$first"; return ;; esac
  ext_pick "$jar" nophone
}
# leaks — сколько раз в ответе последнего api встречаются секреты проверки (ожидаем 0)
leaks() { grep -c -e "$GOOD_SECRET" -e "$WRONG_SECRET" "$WORK/r.json"; }
fresh_admin() { login "$ADMIN" "/admin/&reauth=true" "$ADMIN_PHONE" > /dev/null; }

restore() {
  local failed=0
  remove_person
  "$ROOT/scripts/project/enable-external-login.py" "$REALM" --stub --yandex > /dev/null 2>&1 || failed=1
  AUTH_STEP_UP_MINUTES= docker compose --project-directory "$ROOT" up -d --no-build --force-recreate --wait auth-service > /dev/null 2>&1 || failed=1
  [ "$(idp 'p["enabled"]')" = True ] || failed=1
  rm -rf "$WORK"
  [ "$failed" = 0 ] || { echo "ВНИМАНИЕ: стенд не возвращён к виду песочницы (Яндекс-провайдер или сервис): следующие проверки могут упасть из-за этого"; exit 1; }
}
trap restore EXIT
remove_person # хвосты прошлого прогона

# Срок свежего входа — две минуты на время проверки.
AUTH_STEP_UP_MINUTES=$STEP_UP_MINUTES docker compose --project-directory "$ROOT" up -d --no-build --force-recreate --wait auth-service > /dev/null 2>&1
# --wait дожидается только запуска контейнера: ждём, пока сервис действительно ответит (до минуты).
for _ in $(seq 1 30); do [ "$(curl -s -o /dev/null -w '%{http_code}' "http://localhost:${AUTH_PORT:-8080}/health/ready")" = 200 ] && break; sleep 2; done
require_service
# Журнал сервиса и Keycloak с этого момента: сюда не должен попасть ни один секрет.
LOG_SINCE=$(date -u +%Y-%m-%dT%H:%M:%SZ)

ADMIN="$WORK/admin"; : > "$ADMIN"
MANAGER="$WORK/manager"; : > "$MANAGER"
ANON="$WORK/anon"; : > "$ANON"
fresh_admin
login "$MANAGER" /admin/ "$MANAGER_PHONE" > /dev/null

echo "1. Устройство прав"
check "в «кто я» у админа проекта — право external-login.manage" \
  "$(curl -s -b "$ADMIN" "$API/auth/admin/me" | python3 -c 'import json,sys; print("external-login.manage" in json.load(sys.stdin)["result"]["permissions"])')" True
check "право требует свежего входа: у роли external-login.manage атрибут stepUp=recent" \
  "$(kc_admin "$KC/admin/realms/$REALM/clients?clientId=sandbox-api" | python3 -c 'import json,sys; print(json.load(sys.stdin)[0]["id"])' \
    | xargs -I{} curl -s -H "Authorization: Bearer $(master_token)" "$KC/admin/realms/$REALM/clients/{}/roles/external-login.manage" \
    | python3 -c 'import json,sys; print(json.load(sys.stdin)["attributes"].get("stepUp"))')" "['recent']"
check "у служебной учётки сервиса — роль manage-external-login, а не общие права на провайдеров и realm" \
  "$(kc_admin "$KC/admin/realms/$REALM/users?username=service-account-sandbox-bff&exact=true" \
    | python3 -c 'import json,sys; print(json.load(sys.stdin)[0]["id"])' \
    | xargs -I{} curl -s -H "Authorization: Bearer $(master_token)" "$KC/admin/realms/$REALM/users/{}/role-mappings" \
    | python3 -c 'import json,sys; r=json.load(sys.stdin); m=[x["name"] for x in r["clientMappings"]["realm-management"]["mappings"]]; print("manage-external-login" in [x["name"] for x in r.get("realmMappings",[])], "manage-identity-providers" in m, "manage-realm" in m)')" \
  "True False False"
check "роли manage-external-login нет у людей-админов (только у служебной учётки)" \
  "$(kc_admin "$KC/admin/realms/$REALM/roles/manage-external-login/users" | python3 -c 'import json,sys; print(sorted(u["username"] for u in json.load(sys.stdin)))')" "['service-account-sandbox-bff']"
check "плагин: без токена — 401" "$(curl -s -o /dev/null -w '%{http_code}' "$PLUGIN/yandex")" 401
check "плагин: токеном мастер-админки (другой realm) — 401" "$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $MASTER" "$PLUGIN/yandex")" 401
check "менеджеру — нет (состояние)" "$(api "$MANAGER" GET /auth/admin/external-login | cut -d' ' -f1)" 403
check "менеджеру — нет (сохранить)" "$(api "$MANAGER" PUT /auth/admin/external-login/yandex '{"enabled":false}' | cut -d' ' -f1)" 403
check "без входа — 401" "$(api "$ANON" GET /auth/admin/external-login | cut -d' ' -f1)" 401

echo "2. Состояние: секрет не показывается"
fresh_admin
check "Яндекс настроен песочницей: включён, Client ID, секрет задан" "$(state '(y["alias"], y["configured"], y["enabled"], y["clientId"], y["secretSet"])')" "('yandex', True, True, '$GOOD_ID', True)"
check "адрес возврата для кабинета Яндекса — по публичному адресу Keycloak" "$(state 'y["callbackUrl"]')" "$KC/realms/$REALM/broker/yandex/endpoint"
check "ответ сервиса не содержит секрета" "$(curl -s -b "$ADMIN" "$API/auth/admin/external-login" | grep -c "$GOOD_SECRET")" 0
check "Admin API Keycloak секрет тоже не отдаёт (маска)" "$(idp 'p["config"].get("clientSecret")')" "**********"
check "неизвестный провайдер — 404" "$(api "$ADMIN" PUT /auth/admin/external-login/ghost '{"enabled":false}' | cut -d' ' -f1-2)" "404 externalLogin.unknown_provider"

echo "3. Вход через Яндекс работает; смена секрета действует"
check "вход через Яндекс → /me/" "$(yandex_login)" "→ /me/"
check "человек привязан к yandex" "$(links "$PERSON_LOGIN")" "yandex"
fresh_admin
check "новый (неверный) секрет сохранён: ответ без секрета, подсказка — последние 4 знака, дата есть" \
  "$(api "$ADMIN" PUT /auth/admin/external-login/yandex "$BODY_WRONG" | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); r=json.loads(r); print(c, r["secretSet"], r["secretHint"], bool(r["secretUpdatedAt"]), "wrong-secret" in json.dumps(r))')" \
  "200 True 6789 True False"
check "ответ на сохранение не содержит ни одного из секретов целиком" "$(leaks)" 0
check "Client ID и «включён» не тронуты" "$(state '(y["clientId"], y["enabled"])')" "('$GOOD_ID', True)"
check "с неверным секретом вход у Яндекса не проходит: Keycloak показывает страницу ошибки" "$(yandex_login)" "страница error.ftl"
check "верный секрет возвращён — подсказка «cret»" \
  "$(api "$ADMIN" PUT /auth/admin/external-login/yandex "$BODY_GOOD_SECRET" | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); print(c, json.loads(r)["secretHint"])')" "200 cret"
check "ответ на возврат верного секрета без секрета" "$(leaks)" 0
check "вход через Яндекс снова проходит" "$(yandex_login)" "→ /me/"
check "пустые поля — «не менять»: секрет и Client ID прежние" \
  "$(api "$ADMIN" PUT /auth/admin/external-login/yandex '{"clientId":"","clientSecret":""}' | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); r=json.loads(r); print(c, r["clientId"], r["secretHint"])') $(yandex_login)" \
  "200 $GOOD_ID cret → /me/"

echo "4. Выключить и включить"
fresh_admin
PERSON_ID_BEFORE=$(user_id "$PERSON_LOGIN")
check "выключили" "$(api "$ADMIN" PUT /auth/admin/external-login/yandex '{"enabled":false}' | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); r=json.loads(r); print(c, r["enabled"], r["configured"], r["secretSet"])')" "200 False True True"
check "на экране входа кнопки Яндекса нет" "$(yandex_login)" "нет кнопки yandex"
check "привязка человека к Яндексу осталась" "$(links "$PERSON_LOGIN")" "yandex"
check "секрет и Client ID — прежние" "$(state '(y["clientId"], y["secretHint"])')" "('$GOOD_ID', 'cret')"
check "включили" "$(api "$ADMIN" PUT /auth/admin/external-login/yandex '{"enabled":true}' | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); print(c, json.loads(r)["enabled"])')" "200 True"
check "кнопка вернулась, тот же человек входит по прежней привязке" "$(yandex_login) $([ "$(user_id "$PERSON_LOGIN")" = "$PERSON_ID_BEFORE" ] && echo тот-же || echo другой) $(links "$PERSON_LOGIN")" "→ /me/ тот-же yandex"

echo "5. Провайдера нет — создаётся целиком"
fresh_admin
remove_person # привязки людей удаляются вместе с провайдером (Keycloak): людей убираем заранее, чтобы проверка начиналась с чистого состояния
kc_admin -X DELETE -o /dev/null "$KC/admin/realms/$REALM/identity-provider/instances/yandex"
check "Яндекса нет: не настроен, выключен" "$(state '(y["configured"], y["enabled"], y["clientId"], y["secretSet"])')" "(False, False, None, False)"
check "пока ничего не задано, сохранить нечего — 400" "$(api "$ADMIN" PUT /auth/admin/external-login/yandex '{}' | cut -d' ' -f1-2)" "400 externalLogin.invalid"
check "без секрета создать нельзя — 400, провайдера нет" \
  "$(api "$ADMIN" PUT /auth/admin/external-login/yandex "$BODY_CLIENT_ID_ONLY" | cut -d' ' -f1-2) $(idp 'p["alias"]')" "400 externalLogin.invalid "
check "создан: Client ID, секрет, включён" \
  "$(api "$ADMIN" PUT /auth/admin/external-login/yandex "$BODY_CREATE" | python3 -c 'import sys,json; c,r=sys.stdin.read().split(" ",1); r=json.loads(r); print(c, r["configured"], r["enabled"], r["secretHint"])')" \
  "200 True True cret"
check "ответ на создание не содержит секрета" "$(leaks)" 0
check "в Keycloak: сценарии входа из шаблона, почта подтверждена, токены провайдера не хранятся" \
  "$(idp '(p["firstBrokerLoginFlowAlias"], p["postBrokerLoginFlowAlias"], p["trustEmail"], p["storeToken"], p["linkOnly"], p["hideOnLogin"], p["providerId"])')" \
  "('platform first external login', 'platform after external login', True, False, False, False, 'yandex')"
check "в Keycloak: адреса провайдера — окружения (заглушка), не из запроса" \
  "$(idp 'p["config"].get("tokenUrl")')" "http://idp-stub:8190/yandex/token"
# Привязки людей жили у удалённого провайдера и исчезли вместе с ним: тот же человек при входе через нового провайдера — новый вход, а не возврат.
remove_person
check "вход через созданного провайдера работает" "$(yandex_login)" "→ /me/"

echo "6. Неверное и опасное отклоняется, ничего не меняется"
fresh_admin
BEFORE=$(state '(y["clientId"], y["secretHint"], y["enabled"])')
reject_put() { api "$ADMIN" PUT /auth/admin/external-login/yandex "$1" | cut -d' ' -f1-2; }
check "Client ID с пробелом" "$(reject_put '{"clientId":"with space"}')" "400 invalid.format"
check "Client ID не латиницей" "$(reject_put '{"clientId":"кириллица"}')" "400 invalid.format"
check "Client ID длиннее 100" "$(reject_put "$BODY_LONG_ID")" "400 length.is.invalid"
check "секрет короче 16 знаков" "$(reject_put '{"clientSecret":"short-secret"}')" "400 length.is.invalid"
check "секрет с пробелом внутри" "$(reject_put '{"clientSecret":"has space inside!!"}')" "400 invalid.format"
check "секрет из одних пробелов — не «пусто», а ошибка" "$(reject_put '{"clientSecret":"                    "}')" "400 invalid.format"
check "секрет-ссылка на хранилище Keycloak (\${…}) отклонён" "$(reject_put '{"clientSecret":"${vault.some-key}12345"}')" "400 invalid.format"
check "секрет длиннее 200" "$(reject_put "$BODY_LONG_SECRET")" "400 length.is.invalid"
check "неверный тип поля (enabled=\"abc\") — 400, секрет в ответе не повторён" "$(curl -s -b "$ADMIN" -X PUT -H 'Content-Type: application/json' -d '{"clientSecret":"s3cr3t-value-12345678","enabled":"abc"}' "$API/auth/admin/external-login/yandex" | grep -c 's3cr3t-value-12345678')" 0
check "битый JSON — 400, секрет в ответе не повторён" \
  "$(curl -s -o "$WORK/r.json" -w '%{http_code}' -b "$ADMIN" -X PUT -H 'Content-Type: application/json' -d '{"clientSecret":"s3cr3t-value-12345678",' "$API/auth/admin/external-login/yandex") $(grep -c 's3cr3t-value-12345678' "$WORK/r.json")" "400 0"
check "после отказов ничего не изменилось" "$(state '(y["clientId"], y["secretHint"], y["enabled"])')" "$BEFORE"

echo "7. Журнал и логи: секрета нет"
fresh_admin
check "изменения — в журнале: кто, что изменено (Client ID, включён, секрет заменён или нет)" \
  "$(curl -s -b "$ADMIN" "$API/auth/admin/audit?pageSize=50" | python3 -c '
import json,sys
mine=[i for i in json.load(sys.stdin)["result"]["items"] if i["action"]=="ProjectExternalLoginChanged"]
c=mine[0]["changes"]
recent=[i for i in mine if i["occurredAt"] >= "'"$LOG_SINCE"'"]
print(len(recent) >= 5, bool(mine[0]["actorId"]), sorted(c) if isinstance(c, dict) else "не объект", mine[0]["objectName"])')" \
  "True True ['alias', 'clientId', 'enabled', 'secretChanged'] yandex"
check "в записях журнала нет ни одного из использованных секретов и подсказки" \
  "$(curl -s -b "$ADMIN" "$API/auth/admin/audit?pageSize=50" | grep -c -e "$GOOD_SECRET" -e "$WRONG_SECRET" -e 'secretHint')" 0
LOGS=$(docker compose --project-directory "$ROOT" logs --no-color --since "$LOG_SINCE" keycloak auth-service 2>&1)
check "в логах Keycloak и сервиса нет ни одного из секретов" "$(printf '%s' "$LOGS" | grep -c -e "$GOOD_SECRET" -e "$WRONG_SECRET" -e 's3cr3t-value-12345678')" 0
check "плагин пишет в журнал Keycloak, что изменено (без значений): такие записи есть" "$([ "$(printf '%s' "$LOGS" | grep -c 'Внешний вход yandex в «sandbox»')" -ge 5 ] && echo да || echo нет)" да

echo "8. Свежий вход (step-up): без него 401, после повторного входа работает"
fresh_admin
AUTH1=$(date +%s)
check "свежий вход — сохранение работает" "$(api "$ADMIN" PUT /auth/admin/external-login/yandex '{"enabled":true}' | cut -d' ' -f1)" 200
echo "  … ждём, пока вход перестанет быть свежим ($STEP_UP_MINUTES мин)"
while [ $(( $(date +%s) - AUTH1 )) -le $(( STEP_UP_MINUTES * 60 + 2 )) ]; do sleep 2; done
check "вход состарился — 401 auth.step_up_required (сохранить)" "$(api "$ADMIN" PUT /auth/admin/external-login/yandex '{"enabled":false}' | cut -d' ' -f1-2)" "401 auth.step_up_required"
check "и состояние тоже (право одно на всё)" "$(api "$ADMIN" GET /auth/admin/external-login | cut -d' ' -f1-2)" "401 auth.step_up_required"
check "ничего не изменилось: вход через Яндекс включён" "$(idp 'p["enabled"]')" True
fresh_admin
check "после повторного входа — работает" "$(api "$ADMIN" PUT /auth/admin/external-login/yandex '{"enabled":true}' | cut -d' ' -f1)" 200

summary
