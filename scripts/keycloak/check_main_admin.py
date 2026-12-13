#!/usr/bin/env python3
"""
Проверка команды главных админов (19.3, ADR 0039): временный realm staff-ma, собранный теми же скриптами, что и в бою (new-project.py, setup-staff.py), и
scripts/project/main-admin.py: назначить, снять, передать, последнего без --force не снимает, заблокированного не назначает, при снятии сессии завершаются.
Запускает check-main-admin.sh. Окружение — как у check-staff-login.sh.
"""
import subprocess, sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts/keycloak"))
import check_staff_login as base  # noqa: E402
from keycloak_admin import Admin, KC, master_token  # noqa: E402

REALM = "staff-ma"
SCRIPT = str(ROOT / "scripts/project/main-admin.py")


def main_admin(*args):
    return subprocess.run([SCRIPT, "--realm", REALM, *args], capture_output=True, text=True, check=False)


def state(staff, name):
    user = staff.call("GET", f"/users?username={name}&exact=true")[0]
    api = staff.client("auth-api")
    roles = [role["name"] for role in staff.call("GET", f"/users/{user['id']}/role-mappings/clients/{api['id']}") or []]
    return (user.get("attributes") or {}).get("main_admin") == ["true"], "admin" in roles, user["id"]


def sessions(staff, user_id):
    return len(staff.call("GET", f"/users/{user_id}/sessions") or [])


def open_session(staff, user):
    """Сессия для проверки завершения: прямой вход паролем и кодом (клиент только для проверки)."""
    status, _ = base.call("POST", f"{KC}/realms/{REALM}/protocol/openid-connect/token", {
        "grant_type": "password", "client_id": "ma-probe", "username": user, "password": "Pw-12345-check", "totp": base.totp()}, form=True)
    return status


def run(master):
    base.create_realm(master, REALM, "Сотрудники (проверка главных)", 8083)
    subprocess.run([str(ROOT / "scripts/project/setup-staff.py"), REALM], check=True, capture_output=True)
    staff = Admin(REALM, master)
    staff.call("POST", "/clients", {"clientId": "ma-probe", "publicClient": True, "directAccessGrantsEnabled": True})
    for name in ("alice", "bob", "carol"):
        base.add_staff_user(staff, name)
    banned = base.add_staff_user(staff, "dave")
    staff.call("PUT", f"/users/{banned}", {**staff.call("GET", f"/users/{banned}"), "enabled": False})

    print("1. Назначить")
    base.check("сначала главных нет", "нет" in main_admin("--status").stdout, True)
    base.check("--add alice: успех", main_admin("--add", "alice").returncode, 0)
    base.check("у alice отметка и роль admin в приложении сервиса", state(staff, "alice")[:2], (True, True))
    base.check("повторное назначение безвредно", main_admin("--add", "alice").returncode, 0)
    base.check("--add по почте находит человека", main_admin("--add", "bob@staff-check.test").returncode, 0)
    base.check("--add заблокированного отказан", main_admin("--add", "dave").returncode != 0, True)
    base.check("у заблокированного отметки нет", state(staff, "dave")[:2], (False, False))
    base.check("--add несуществующего отказан", main_admin("--add", "nobody").returncode != 0, True)
    base.check("статус называет обоих", all(n in main_admin("--status").stdout for n in ("alice", "bob")), True)

    print("2. Снять")
    base.check("сессия bob открыта", open_session(staff, "bob"), 200)
    base.check("сессия есть", sessions(staff, state(staff, "bob")[2]) > 0, True)
    base.check("--remove bob: успех", main_admin("--remove", "bob").returncode, 0)
    base.check("у bob нет ни отметки, ни роли", state(staff, "bob")[:2], (False, False))
    base.check("сессии bob завершены (проекты тоже получают отзыв)", sessions(staff, state(staff, "bob")[2]), 0)
    base.check("снять не-главного — не ошибка и ничего не меняет", main_admin("--remove", "carol").returncode, 0)
    base.check("последнего главного без --force не снимает", main_admin("--remove", "alice").returncode != 0, True)
    base.check("последний главный остался", state(staff, "alice")[:2], (True, True))

    print("3. Передать")
    base.check("--transfer-to carol: успех", main_admin("--transfer-to", "carol").returncode, 0)
    base.check("главный теперь только carol", (state(staff, "carol")[:2], state(staff, "alice")[:2]), ((True, True), (False, False)))
    base.check("--force снимает последнего", main_admin("--remove", "carol", "--force").returncode, 0)
    base.check("главных не осталось", "нет" in main_admin("--status").stdout, True)

    print("4. Не вход сотрудников")
    wrong = subprocess.run([SCRIPT, "--realm", "master", "--status"], capture_output=True, text=True, check=False)
    base.check("realm без приложения сервиса отказан понятным сообщением", (wrong.returncode != 0, "нет приложения" in wrong.stderr), (True, True))


def main():
    master = master_token()
    base.call("DELETE", f"{KC}/admin/realms/{REALM}", headers={"Authorization": f"Bearer {master}"})
    try:
        run(master)
    finally:
        base.call("DELETE", f"{KC}/admin/realms/{REALM}", headers={"Authorization": f"Bearer {master}"})
    print(f"\nПройдено: {base.PASS}, не пройдено: {base.FAIL}")
    sys.exit(1 if base.FAIL else 0)


if __name__ == "__main__":
    main()
