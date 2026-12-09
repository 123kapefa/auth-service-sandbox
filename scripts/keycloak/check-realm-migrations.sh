#!/usr/bin/env bash
# Проверка этапа 11.6 (docs/migrations.md): мигратор настроек проектов (realm). Realm песочницы откатывается к виду
# «создан до этапа 6б» (без кабинета, оформления, смены номера, предложения ключа, настроек входа и капчи, без версии),
# затем — развёртывание: контейнер realm-migrator, как при каждом docker compose up. Он применяет все миграции, realm —
# как из шаблона; повторный запуск ничего не меняет. После проверки realm снова в порядке — дальше check-6b.sh и
# check-10.sh проверяют кабинет и вход на этом, мигрированном, realm.
# Запуск: стенд поднят (docker compose up -d --build --wait), затем
#   scripts/keycloak/check-realm-migrations.sh
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
KC="${KC:-http://localhost:${KEYCLOAK_PORT:-8180}}"
REALM=sandbox
CAPTCHA=https://smartcaptcha.yandexcloud.net
LATEST=$(ls "$ROOT"/scripts/project/realm-migrations/[0-9][0-9][0-9][0-9]-*.py | wc -l | tr -d ' ')

# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"

MASTER=$(master_token)
# kc_get <путь Admin API> <python-выражение над r>
kc_get() { curl -s -H "Authorization: Bearer $MASTER" "$KC/admin/realms/$REALM$1" | python3 -c "import json,sys; r=json.load(sys.stdin); print($2)"; }
kc_put() { curl -s -o /dev/null -w '%{http_code}' -X "$1" -H "Authorization: Bearer $MASTER" -H 'Content-Type: application/json' -d "$3" "$KC/admin/realms/$REALM$2"; }
BFF_ID=$(kc_get "/clients?clientId=sandbox-bff" 'r[0]["id"]')
API_ID=$(kc_get "/clients?clientId=sandbox-api" 'r[0]["id"]')
SA_ID=$(kc_get "/clients/$BFF_ID/service-account-user" 'r["id"]')

# Сценарий сброса пароля realm и его первый шаг (миграция 0003).
reset_flow() {
  local flow
  flow=$(kc_get "" 'r["resetCredentialsFlow"]')
  echo "$flow: $(kc_get "/authentication/flows/${flow// /%20}/executions" 'r[0]["providerId"]')"
}
# Профиль пользователя (миграция 0008): username и phone правит только admin (phone — неуправляемый атрибут: политика не ENABLED).
profile_locked() {
  kc_get /users/profile 'any(a["name"] == "username" for a in r["attributes"]) and all(a.get("permissions", {}).get("edit") == ["admin"] for a in r["attributes"] if a["name"] in ("username", "phone")) and (any(a["name"] == "phone" for a in r["attributes"]) or r.get("unmanagedAttributePolicy") != "ENABLED")'
}
# Кабинет Keycloak (миграция 0004): включены ли клиенты account и account-console.
account_clients() { echo "$(kc_get "/clients?clientId=account" 'r[0]["enabled"]')/$(kc_get "/clients?clientId=account-console" 'r[0]["enabled"]')"; }
# Шаг «подтвердите, что аккаунт ваш» при привязке внешнего входа (миграция 0011): последний в сценарии «platform link existing».
link_step() { kc_get "/authentication/flows/platform%20link%20existing/executions" '[e["providerId"] + "/" + e["requirement"] for e in r if e["providerId"] != "idp-confirm-link"]'; }
# Всё, что дают миграции 0001 (6б), 0002 (10), 0003 (сброс пароля), 0004 (кабинет Keycloak) 0006 (согласие), 0009 (второй фактор для ролей с правами управления), 0007 (слушатель событий без логина в логе) 0008 (право смены номера за человека, разрешение менять логин-номер и закрытый для пользователей профиль) 0010 (проверка паролей по базам утечек), 0011 (привязка внешнего входа кодом) 0012 (приложения из админки: роль manage-apps и право apps.manage) и 0013 (внешний вход из админки: роль manage-external-login и право external-login.manage), — одной строкой.
migrated() {
  echo "почта: $(kc_get /authentication/required-actions/UPDATE_EMAIL 'r["enabled"], r["config"].get("verifyEmail")')" \
    "· возврат: $(kc_get "/clients/$BFF_ID" 'bool(r.get("baseUrl"))')" \
    "· учётка: $(kc_get "/users/$SA_ID/role-mappings/realm" 'sorted(x["name"] for x in r if x["name"].startswith("manage-"))')" \
    "· admin: $(kc_get "/clients/$API_ID/roles/admin/composites" 'sorted(x["name"] for x in r if x["name"] in ("apps.manage", "branding.manage", "external-login.manage", "invitations.manage", "sign-in.manage", "users.phone.change"))')" \
    "· номер: $(kc_get /authentication/required-actions/platform-update-phone 'r["enabled"]')" \
    "· ключ: $(kc_get /authentication/required-actions/platform-passkey-offer 'r["enabled"]')" \
    "· согласие: $(kc_get /authentication/required-actions/platform-consent 'r["enabled"], r["defaultAction"]')" \
    "· второй фактор: $(kc_get /authentication/required-actions/platform-admin-second-factor 'r["enabled"], r["defaultAction"]')" \
    "· слушатели: $(kc_get "" 'r.get("eventsListeners")')" \
    "· логин: $(kc_get "" 'r["editUsernameAllowed"]')" \
    "· профиль: $(profile_locked)" \
    "· капча: $(kc_get "" '"'"$CAPTCHA"'" in r["browserSecurityHeaders"]["contentSecurityPolicy"]')" \
    "· сброс: $(reset_flow)" \
    "· кабинет Keycloak: $(account_clients)" \
    "· пароли: $(kc_get "" '"platformPwned(on)" in r["passwordPolicy"]')" \
    "· привязка: $(link_step)"
}
# Снимок realm, который могла тронуть миграция: настройки, действия, роли, клиент входа, состав admin.
snapshot() {
  for path in "" /users/profile /authentication/required-actions /roles "/clients/$BFF_ID" "/clients/$API_ID/roles/admin/composites" \
      "/users/$SA_ID/role-mappings/realm"; do
    curl -s -H "Authorization: Bearer $MASTER" "$KC/admin/realms/$REALM$path"
  done | sha256sum | cut -d' ' -f1
}
# deploy — развёртывание: контейнер мигратора, как при docker compose up. Печатает его вывод.
deploy() { COMPOSE_IGNORE_ORPHANS=1 docker compose --project-directory "$ROOT" --progress quiet run --rm --no-deps realm-migrator 2>&1; }

TEMPLATE="почта: True true · возврат: True · учётка: ['manage-apps', 'manage-branding', 'manage-external-login', 'manage-sign-in'] · admin: ['apps.manage', 'branding.manage', 'external-login.manage', 'invitations.manage', 'sign-in.manage', 'users.phone.change'] · номер: True · ключ: True · согласие: True False · второй фактор: True False · слушатели: ['platform-event-log'] · логин: True · профиль: True · капча: True · сброс: platform reset credentials: platform-reset-choose-user · кабинет Keycloak: False/False · пароли: True · привязка: ['platform-link-confirm/REQUIRED']"

echo "1. Стенд из шаблона"
check "realm — как из шаблона, версия — последняя" "$(migrated) / $(kc_get "" 'r["attributes"].get("platform.realmVersion")')" "$TEMPLATE / $LATEST"
check "мигратору делать нечего" "$(deploy | sed -n 1p)" "$REALM: версия $LATEST, изменений нет"

echo "2. Realm, созданный до этапа 6б"
# Свои атрибуты проекта (оформление, настройки кодов) мигратор не трогает: метка — чтобы хоть один был.
kc_put PUT "" "$(kc_get "" 'json.dumps({"attributes": {**r["attributes"], "platform.check.realm-migrations": "keep"}})')" > /dev/null
others() { kc_get "" 'json.dumps({k: v for k, v in sorted(r["attributes"].items()) if k != "platform.realmVersion"})'; }
kc_put PUT /authentication/required-actions/UPDATE_EMAIL \
  "$(kc_get /authentication/required-actions/UPDATE_EMAIL 'json.dumps({**r, "enabled": False, "config": {}})')" > /dev/null
for action in platform-update-phone platform-passkey-offer platform-consent platform-admin-second-factor; do
  kc_put PUT "/authentication/required-actions/$action" \
    "$(kc_get "/authentication/required-actions/$action" 'json.dumps({**r, "enabled": False})')" > /dev/null
done
kc_put PUT "/clients/$BFF_ID" "$(kc_get "/clients/$BFF_ID" 'json.dumps({**r, "baseUrl": ""})')" > /dev/null
kc_put DELETE "/clients/$API_ID/roles/admin/composites" \
  "[$(kc_get "/clients/$API_ID/roles/apps.manage" 'json.dumps(r)'), $(kc_get "/clients/$API_ID/roles/external-login.manage" 'json.dumps(r)'), $(kc_get "/clients/$API_ID/roles/branding.manage" 'json.dumps(r)'), $(kc_get "/clients/$API_ID/roles/sign-in.manage" 'json.dumps(r)'), $(kc_get "/clients/$API_ID/roles/invitations.manage" 'json.dumps(r)'), $(kc_get "/clients/$API_ID/roles/users.phone.change" 'json.dumps(r)')]" > /dev/null
kc_put DELETE /roles/manage-branding "" > /dev/null
kc_put DELETE /roles/manage-sign-in "" > /dev/null
kc_put DELETE /roles/manage-apps "" > /dev/null   # миграция 0012: роль приложений из админки
kc_put DELETE /roles/manage-external-login "" > /dev/null   # миграция 0013: роль внешнего входа из админки
CSP_OLD=$(kc_get "" 'r["browserSecurityHeaders"]["contentSecurityPolicy"].replace(" '"$CAPTCHA"'", "")')
kc_put PUT "" "$(kc_get "" 'json.dumps({"browserSecurityHeaders": {**r["browserSecurityHeaders"], "contentSecurityPolicy": "'"$CSP_OLD"'"}, "attributes": {k: v for k, v in r["attributes"].items() if k != "platform.realmVersion"}})')" > /dev/null
# Профиль пользователя (миграция 0008) — как до неё: username правит и сам человек, неуправляемые атрибуты (phone) открыты.
kc_put PUT /users/profile "$(kc_get /users/profile 'json.dumps({**r, "unmanagedAttributePolicy": "ENABLED", "attributes": [{**a, "permissions": {"view": ["admin", "user"], "edit": ["admin", "user"]}} if a["name"] == "username" else a for a in r["attributes"]]})')" > /dev/null
# Слушатель событий в лог (миграция 0007) — возвращаем штатный.
kc_put PUT "" '{"eventsListeners": ["jboss-logging"], "editUsernameAllowed": false}' > /dev/null
# Политика паролей без проверки по утечкам (миграция 0010) — как до неё.
kc_put PUT "" '{"passwordPolicy": "length(8) and maxLength(128) and notUsername"}' > /dev/null
# Привязка внешнего входа — шаг «пароль» вместо «пароль или код» (миграция 0011) — как до неё: старый шаг REQUIRED, нового нет.
kc_put DELETE "/authentication/executions/$(kc_get "/authentication/flows/platform%20link%20existing/executions" '[e["id"] for e in r if e["providerId"] == "platform-link-confirm"][0]')" "" > /dev/null
kc_put POST /authentication/flows/platform%20link%20existing/executions/execution '{"provider": "platform-link-password"}' > /dev/null
# POST создаёт шаг выключенным — как в настоящем старом realm, он должен быть обязательным.
kc_put PUT /authentication/flows/platform%20link%20existing/executions \
  "$(kc_get "/authentication/flows/platform%20link%20existing/executions" 'json.dumps({**[e for e in r if e["providerId"] == "platform-link-password"][0], "requirement": "REQUIRED"})')" > /dev/null
# Сброс пароля — встроенный сценарий, копию (миграция 0003) удаляем.
kc_put PUT "" '{"resetCredentialsFlow": "reset credentials"}' > /dev/null
kc_put DELETE "/authentication/flows/$(kc_get "/authentication/flows" '[f["id"] for f in r if f["alias"] == "platform reset credentials"][0]')" "" > /dev/null
for client in account account-console; do
  kc_put PUT "/clients/$(kc_get "/clients?clientId=$client" 'r[0]["id"]')" "$(kc_get "/clients?clientId=$client" 'json.dumps({**r[0], "enabled": True})')" > /dev/null
done
OTHERS=$(others)
check "до развёртывания: ничего из 6б и 10" "$(migrated)" \
  "почта: False None · возврат: False · учётка: [] · admin: [] · номер: False · ключ: False · согласие: False False · второй фактор: False False · слушатели: ['jboss-logging'] · логин: False · профиль: False · капча: False · сброс: reset credentials: reset-credentials-choose-user · кабинет Keycloak: True/True · пароли: False · привязка: ['platform-link-password/REQUIRED']"
check "до развёртывания: версии нет" "$(kc_get "" 'r["attributes"].get("platform.realmVersion")') / $("$ROOT/scripts/project/migrate-realms.py" --status "$REALM")" \
  "None / $REALM: версия 0 из $LATEST"

echo "3. Развёртывание: мигратор"
OUT=$(deploy)
check "мигратор применил все миграции по порядку" \
  "$(echo "$OUT" | head -1) / $(echo "$OUT" | sed -n 's/^  \([0-9]*-[a-z0-9-]*\):.*/\1/p' | tr '\n' ' ')" \
  "$REALM: версия 0 → $LATEST / $(cd "$ROOT/scripts/project/realm-migrations" && ls [0-9]*.py | sed 's/\.py$//' | tr '\n' ' ')"
check "realm — как из шаблона, версия — последняя" "$(migrated) / $(kc_get "" 'r["attributes"].get("platform.realmVersion")')" "$TEMPLATE / $LATEST"
check "свои атрибуты проекта — не тронуты" "$(others)" "$OTHERS"
check "CSP — как была, с капчей" "$(kc_get "" 'r["browserSecurityHeaders"]["contentSecurityPolicy"]')" \
  "$(echo "$CSP_OLD" | sed "s#frame-src 'self'#frame-src 'self' $CAPTCHA#")"

echo "4. Повторное развёртывание"
BEFORE=$(snapshot)
check "мигратор: изменений нет" "$(deploy | sed -n 1p)" "$REALM: версия $LATEST, изменений нет"
check "realm не изменился (снимок настроек, действий, ролей, клиентов)" "$(snapshot)" "$BEFORE"

echo "5. Версия новее мигратора (развернули старую версию сервиса)"
version_attr() { kc_put PUT "" "$(kc_get "" 'json.dumps({"attributes": {**r["attributes"], "platform.realmVersion": "'"$1"'"}})')" > /dev/null; }
version_attr $((LATEST + 1))
OUT=$(deploy); CODE=$?
check "мигратор пропускает realm, не падает" "$(echo "$OUT" | head -1; echo "код $CODE")" \
  "$REALM: версия $((LATEST + 1)) новее мигратора ($LATEST) — пропущен (развёрнута старая версия?)
код 0"
version_attr "$LATEST"
kc_put PUT "" "$(kc_get "" 'json.dumps({"attributes": {k: v for k, v in r["attributes"].items() if k != "platform.check.realm-migrations"}})')" > /dev/null

echo "6. Миграция 0008 не включает разрешение менять логин, если профиль не прочитать"
# Подставной Admin: чтение профиля падает — миграция обязана упасть, не дойдя до PUT realm с editUsernameAllowed.
OUT=$(PYTHONDONTWRITEBYTECODE=1 python3 - "$ROOT/scripts/project" <<'PY'
import sys
sys.path.insert(0, sys.argv[1])
from keycloak_admin import load_script

class Admin:
    realm = "fake"
    def __init__(self, profile): self.profile, self.calls = profile, []
    def client(self, client_id): return {"id": "c1", "clientId": client_id}
    def role(self, client_uuid, name): return {"name": name}
    def call(self, method, path, body=None, ok=(200, 201, 204)):
        self.calls.append((method, path, body))
        if (method, path) == ("GET", "/users/profile"):
            if self.profile == "unreadable":
                raise SystemExit("GET /users/profile: 403")
            return self.profile

migration = load_script("realm-migrations/0008-phone-change.py")

def flag_enabled(admin): return any(c[0] == "PUT" and c[1] == "" for c in admin.calls)

def run(profile):
    admin = Admin(profile)
    try:
        migration.apply(admin)
        return admin, "ok"
    except SystemExit:
        return admin, "exit"

admin, result = run("unreadable")
print("не читается:", result, "флаг:", flag_enabled(admin))
admin, result = run({"attributes": [{"name": "email"}]})
print("без username:", result, "флаг:", flag_enabled(admin))
open_profile = {"unmanagedAttributePolicy": "ENABLED", "attributes": [
    {"name": "username", "permissions": {"view": ["admin", "user"], "edit": ["admin", "user"]}}, {"name": "phone"}]}
admin, result = run(open_profile)
puts = [c for c in admin.calls if c[:2] == ("PUT", "/users/profile")]
saved = puts[0][2] if puts else {}
by_name = {a["name"]: a for a in saved.get("attributes", [])}
print("открытый профиль:", result, "флаг:", flag_enabled(admin),
      "username:", by_name.get("username", {}).get("permissions", {}).get("edit"),
      "phone:", by_name.get("phone", {}).get("permissions", {}).get("edit"),
      "политика:", saved.get("unmanagedAttributePolicy"))
undeclared = {"unmanagedAttributePolicy": "ENABLED", "attributes": [{"name": "username", "permissions": {"edit": ["admin"]}}]}
admin, result = run(undeclared)
puts = [c for c in admin.calls if c[:2] == ("PUT", "/users/profile")]
print("phone не объявлен:", result, "политика:", puts[0][2].get("unmanagedAttributePolicy") if puts else None)
closed = {"unmanagedAttributePolicy": "ADMIN_EDIT", "attributes": [{"name": "username", "permissions": {"view": ["admin", "user"], "edit": ["admin"]}}]}
admin, result = run(closed)
print("закрытый профиль:", result, "записей профиля:", len([c for c in admin.calls if c[:2] == ("PUT", "/users/profile")]), "флаг:", flag_enabled(admin))
PY
)
check "профиль не читается — миграция падает, флаг не включён" "$(echo "$OUT" | grep '^не читается')" "не читается: exit флаг: False"
check "в профиле нет username — миграция падает, флаг не включён" "$(echo "$OUT" | grep '^без username')" "без username: exit флаг: False"
check "открытый профиль закрывается до включения флага (username, phone, политика)" "$(echo "$OUT" | grep '^открытый профиль')" \
  "открытый профиль: ok флаг: True username: ['admin'] phone: ['admin'] политика: ENABLED"
check "phone не объявлен, неуправляемые атрибуты открыты — политика закрывается" "$(echo "$OUT" | grep '^phone не объявлен')" "phone не объявлен: ok политика: ADMIN_EDIT"
check "закрытый профиль — без записи" "$(echo "$OUT" | grep '^закрытый профиль')" "закрытый профиль: ok записей профиля: 0 флаг: True"

echo "7. Миграция 0010 добавляет проверку паролей по утечкам и не трогает остальные правила"
OUT=$(PYTHONDONTWRITEBYTECODE=1 python3 - "$ROOT/scripts/project" <<'PY'
import sys
sys.path.insert(0, sys.argv[1])
from keycloak_admin import load_script

class Admin:
    realm = "fake"
    def __init__(self, policy): self.policy, self.calls = policy, []
    def call(self, method, path, body=None, ok=(200, 201, 204)):
        self.calls.append((method, path, body))
        if (method, path) == ("GET", ""):
            return {"passwordPolicy": self.policy}

migration = load_script("realm-migrations/0010-pwned-password-policy.py")

def run(policy):
    admin = Admin(policy)
    migration.apply(admin)
    return [c[2]["passwordPolicy"] for c in admin.calls if c[0] == "PUT"]

print("старая политика:", run("length(8) and maxLength(128) and notUsername"))
print("пустая политика:", run(""))
print("уже есть:", run("length(8) and platformPwned(on)"))
PY
)
check "в политику без проверки добавляется platformPwned(on), остальное — как было" "$(echo "$OUT" | grep '^старая')" \
  "старая политика: ['length(8) and maxLength(128) and notUsername and platformPwned(on)']"
check "пустая политика — только проверка по утечкам" "$(echo "$OUT" | grep '^пустая')" "пустая политика: ['platformPwned(on)']"
check "проверка уже есть — запись не нужна" "$(echo "$OUT" | grep '^уже есть')" "уже есть: []"

echo "8. Миграция 0011: привязка ни на миг не остаётся без подтверждения, чужие 404 не маскируются"
OUT=$(PYTHONDONTWRITEBYTECODE=1 python3 - "$ROOT/scripts/project" <<'PY'
import sys
sys.path.insert(0, sys.argv[1])
from keycloak_admin import load_script

class Admin:
    realm = "fake"
    def __init__(self, items, missing=False):
        self.items, self.missing, self.log = items, missing, []
    def call(self, method, path, body=None, ok=(200, 201, 204)):
        if method == "GET":
            if self.missing:
                raise SystemExit(f"GET {path}: 404 flow not found")
            return [dict(e) for e in self.items]
        self.log.append(method + (":" + body["requirement"] if method == "PUT" else ":" + body["provider"] if method == "POST" else ""))
        if method == "POST":
            self.items.append({"id": "n", "providerId": body["provider"], "requirement": "DISABLED"})
        elif method == "PUT":
            for e in self.items:
                if e["providerId"] == body["providerId"]:
                    e["requirement"] = body["requirement"]
        elif method == "DELETE":
            self.items = [e for e in self.items if e["id"] != path.rsplit("/", 1)[1]]

migration = load_script("realm-migrations/0011-link-by-code.py")

# Настоящий старый realm: старый шаг REQUIRED, нового нет. Порядок: новый создан → сразу REQUIRED → только потом старый удалён.
admin = Admin([{"id": "c", "providerId": "idp-confirm-link", "requirement": "REQUIRED"},
               {"id": "o", "providerId": "platform-link-password", "requirement": "REQUIRED"}])
migration.apply(admin)
print("порядок:", admin.log)
print("итог:", [(e["providerId"], e["requirement"]) for e in admin.items if e["providerId"].startswith("platform")])
# Оборванный прогон: новый создан, но выключен, старый ещё есть — достраивается.
admin = Admin([{"id": "o", "providerId": "platform-link-password", "requirement": "REQUIRED"},
               {"id": "n", "providerId": "platform-link-confirm", "requirement": "DISABLED"}])
migration.apply(admin)
print("оборванный:", admin.log, [(e["providerId"], e["requirement"]) for e in admin.items])
# Уже сделано — ничего не пишет.
admin = Admin([{"id": "n", "providerId": "platform-link-confirm", "requirement": "REQUIRED"}])
migration.apply(admin)
print("повтор:", admin.log)
# Сценария нет (404) — понятная ошибка, а не тихий пропуск.
try:
    migration.apply(Admin([], missing=True))
    print("нет сценария: прошло")
except SystemExit as error:
    print("нет сценария: ошибка", "не прочитан" in str(error) and "404" in str(error))
PY
)
check "новый шаг создан, сразу REQUIRED, и только потом удалён старый" "$(echo "$OUT" | grep '^порядок')" "порядок: ['POST:platform-link-confirm', 'PUT:REQUIRED', 'DELETE']"
check "в итоге один шаг — обязательное подтверждение" "$(echo "$OUT" | grep '^итог')" "итог: [('platform-link-confirm', 'REQUIRED')]"
check "оборванный прогон достраивается" "$(echo "$OUT" | grep '^оборванный')" "оборванный: ['PUT:REQUIRED', 'DELETE'] [('platform-link-confirm', 'REQUIRED')]"
check "повторный прогон ничего не пишет" "$(echo "$OUT" | grep '^повтор')" "повтор: []"
check "сценария нет — понятная ошибка, а не пропуск" "$(echo "$OUT" | grep '^нет сценария')" "нет сценария: ошибка True"

summary
