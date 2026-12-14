#!/usr/bin/env python3
"""
Проверка перехода действующей установки на вход сотрудников (19.9, ADR 0039). Запускает check-adopt-staff.sh.
«Старая» установка — realm проекта из шаблона с админами, как до этапа 19 (без входа сотрудников): три админа (почта, только номер, без адреса), группа с ролью админа,
менеджер и покупатель; рядом realm входа сотрудников, где у одного админа уже есть рабочий аккаунт. Проверяется весь путь scripts/project/adopt-staff.py:
план ничего не меняет; шаг 1–2 создаёт аккаунты и привязку, не трогая права; шаг 3 не включается без главного админа со вторым фактором, затем снимает права управления только
у непривязанных; вход через staff сохраняет роль и права; откат возвращает всё. Создаёт и удаляет realm adopt-old и adopt-staff — только на одноразовом Keycloak.
"""
import json
import os
import subprocess
import sys
import urllib.parse
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts/keycloak"))
sys.path.insert(0, str(ROOT / "scripts/project"))
import check_staff_login as base  # noqa: E402
from keycloak_admin import Admin, KC, master_token  # noqa: E402

OLD, STAFF = "adopt-old", "adopt-staff"
SCRIPT = str(ROOT / "scripts/project/adopt-staff.py")
INTERNAL = os.environ.get("KC_INTERNAL", KC)
PRIVILEGED = {"users.roles.manage", "roles.manage", "users.credentials.manage", "sign-in.manage", "services.manage"}


def adopt(*args, cwd=None):
    return subprocess.run([SCRIPT, OLD, "--staff-realm", STAFF, "--public", KC, "--internal", INTERNAL, *args], capture_output=True, text=True, cwd=cwd, check=False)


def add_old_user(old, api, name, email=None, verified=False, phone=None, roles=("admin",), mode="admin"):
    attributes = {"active_mode": [mode]}
    if phone:
        attributes["phone"] = [phone]
    body = {"username": name, "enabled": True, "attributes": attributes, "requiredActions": [], "credentials": [{"type": "password", "value": "Pw-12345-check", "temporary": False}]}
    if email:
        body.update({"email": email, "emailVerified": verified})
    old.call("POST", "/users", body)
    user = old.call("GET", f"/users?username={name}&exact=true")[0]
    for role in roles:
        old.call("POST", f"/users/{user['id']}/role-mappings/clients/{api['id']}", [old.role(api["id"], role)])
    return user["id"]


def roles_of(old, api, user_id):
    return sorted(role["name"] for role in old.call("GET", f"/users/{user_id}/role-mappings/clients/{api['id']}") or [])


def run(master):
    old, staff = Admin(OLD, master), Admin(STAFF, master)
    base.create_realm(master, OLD, "Действующий проект", 8091)
    base.create_realm(master, STAFF, "Сотрудники", 8092)
    subprocess.run([str(ROOT / "scripts/project/setup-staff.py"), STAFF], check=True, capture_output=True)
    api = old.client("auth-api")
    old.call("POST", "/clients", {"clientId": "check-web", "publicClient": True, "standardFlowEnabled": True, "redirectUris": [base.CB], "protocolMappers": [
        {"name": "roles", "protocol": "openid-connect", "protocolMapper": "platform-app-roles",
         "config": {"roles.client": "auth-api", "access.token.claim": "true", "userinfo.token.claim": "true"}}]})

    print("0. Действующая установка до перехода")
    # У первого админа уже есть рабочий аккаунт (пароль и второй фактор): переход привяжет его, а не заведёт второй.
    base.STAFF, base.SHOP = STAFF, OLD
    existing_staff = base.add_staff_user(staff, "boss")  # boss@staff-check.test, подтверждена, второй фактор есть
    boss = add_old_user(old, api, "boss", "boss@staff-check.test", True)
    phoned = add_old_user(old, api, "phoned", phone="+79990001122")
    nocontact = add_old_user(old, api, "nocontact")
    manager = add_old_user(old, api, "mgr", "mgr@x.test", True, roles=("manager",), mode="manager")
    customer = add_old_user(old, api, "cust", "cust@x.test", True, roles=(), mode="customer")
    group = old.call("POST", "/groups", {"name": "ops"}, ok=(201,))
    gid = old.call("GET", "/groups?search=ops")[0]["id"]
    old.call("POST", f"/groups/{gid}/role-mappings/clients/{api['id']}", [old.role(api["id"], "admin")])
    realm_before = old.call("GET", "").get("attributes", {}).get("platform.staff-only-admin")

    print("1. План ничего не меняет")
    plan = adopt()
    base.check("план показывает админов, непереводимого и группу", all(text in plan.stdout for text in ("boss", "phoned", "nocontact", "НЕЛЬЗЯ", "ops")), True)
    base.check("менеджер и покупатель в списке админов не упомянуты", ("mgr:" in plan.stdout, "cust:" in plan.stdout), (False, False))
    base.check("после плана нет ни провайдера, ни режима, ни новых аккаунтов", (
        len(old.call("GET", "/identity-provider/instances")), old.call("GET", "").get("attributes", {}).get("platform.staff-only-admin"), len(staff.call("GET", "/users"))),
        (0, realm_before, 1))

    print("2. Шаги 1–2: связь без режима, рабочие аккаунты и привязка")
    applied = adopt("--apply", "--main-admin", "phoned-placeholder")
    base.check("главный админ должен существовать в staff: неизвестного скрипт отказывает", applied.returncode != 0, True)
    applied = adopt("--apply")
    base.check("--apply выполнен", applied.returncode, 0)
    if applied.returncode:
        print(applied.stdout, applied.stderr)
    base.check("провайдер staff создан, режим НЕ включён (админы работают как раньше)", (
        [i["alias"] for i in old.call("GET", "/identity-provider/instances")], old.call("GET", "").get("attributes", {}).get("platform.staff-only-admin")), (["staff"], realm_before))
    base.check("права у всех админов на месте", (roles_of(old, api, boss), roles_of(old, api, phoned), roles_of(old, api, nocontact)), (["admin"], ["admin"], ["admin"]))
    links = {name: [l["userId"] for l in old.call("GET", f"/users/{uid}/federated-identity") or []] for name, uid in (("boss", boss), ("phoned", phoned), ("nocontact", nocontact))}
    base.check("boss привязан к уже существующему рабочему аккаунту, а не к новому", links["boss"], [existing_staff])
    base.check("phoned — к новому аккаунту по номеру, nocontact не привязан", (len(links["phoned"]), links["nocontact"]), (1, []))
    created = staff.call("GET", f"/users/{links['phoned'][0]}")
    base.check("рабочий аккаунт по номеру — без пароля, с номером", ((created.get("attributes") or {}).get("phone"), any(c["type"] == "password" for c in staff.call("GET", f"/users/{created['id']}/credentials"))), (["+79990001122"], False))
    count = len(staff.call("GET", "/users"))
    again = adopt("--apply")
    base.check("повторный запуск ничего не добавляет", (again.returncode, len(staff.call("GET", "/users"))), (0, count))

    print("3. Шаг 3: режим включается только при главном админе со вторым фактором")
    refused = adopt("--enforce")
    base.check("без главного админа отказано", (refused.returncode != 0, "главного админа" in refused.stderr + refused.stdout), (True, True))
    adopt("--apply", "--main-admin", "79990001122")
    refused = adopt("--enforce")
    base.check("главный админ есть, но без второго фактора (не входил) — отказано", (refused.returncode != 0, "вторым фактором" in refused.stderr + refused.stdout), (True, True))
    adopt("--apply", "--main-admin", "boss@staff-check.test")  # у boss рабочий аккаунт со вторым фактором: режим теперь можно включить
    work = Path(os.environ.get("TMPDIR", "/tmp")) / "adopt-check"
    work.mkdir(exist_ok=True)
    for old_file in work.glob("adopt-staff-*.json"):
        old_file.unlink()
    enforced = adopt("--enforce", cwd=work)
    base.check("--enforce выполнен", enforced.returncode, 0)
    if enforced.returncode:
        print(enforced.stdout, enforced.stderr)
    rollback = next(work.glob("adopt-staff-*.json"), None)
    base.check("файл отката записан", rollback is not None, True)
    base.check("у привязанных роли остались, у непривязанного — сняты", (roles_of(old, api, boss), roles_of(old, api, phoned), roles_of(old, api, nocontact)), (["admin"], ["admin"], []))
    base.check("менеджер и покупатель не тронуты", (roles_of(old, api, manager), roles_of(old, api, customer)), (["manager"], []))
    base.check("режим включён", old.call("GET", "").get("attributes", {}).get("platform.staff-only-admin"), "true")

    print("4. Админ входит через staff: роль и права сохранились")
    jar, q = base.login_any_shift("boss")
    token = base.tokens(q) if q else None
    claims = base.claims(token["access_token"]) if token else {}
    base.check("boss вошёл через staff в свой прежний аккаунт", (token is not None, claims.get("sub") == boss), (True, True))
    base.check("роль admin и права управления на месте", ("admin" in (claims.get("role") or []), bool(set(claims.get("permissions") or []) & PRIVILEGED)), (True, True))

    print("5. Откат")
    back = adopt("--rollback", str(rollback))
    base.check("--rollback выполнен", back.returncode, 0)
    base.check("роли непривязанного возвращены, режим выключен", (roles_of(old, api, nocontact), old.call("GET", "").get("attributes", {}).get("platform.staff-only-admin")), (["admin"], "false"))
    base.check("группа с ролью админа осталась нетронутой на всех шагах", len(old.call("GET", f"/groups/{gid}/role-mappings/clients/{api['id']}")), 1)


def main():
    master = master_token()

    def clean():
        for realm in (OLD, STAFF):
            base.call("DELETE", f"{KC}/admin/realms/{realm}", headers={"Authorization": f"Bearer {master}"})

    clean()
    try:
        run(master)
    finally:
        clean()
    print(f"\nПройдено: {base.PASS}, не пройдено: {base.FAIL}")
    sys.exit(1 if base.FAIL else 0)


if __name__ == "__main__":
    main()
